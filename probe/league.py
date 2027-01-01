import http.server,ssl,json,time,os
S=dict(t=100.0,at=time.time(),paused=True,speed=1.0,length=1500.0)
def now(): return min(S['length'],S['t']+(0 if S['paused'] else (time.time()-S['at'])*S['speed']))
def seek(t=None,p=None,s=None):
    n=now(); S['t']=n if t is None else t; S['at']=time.time()
    if p is not None:S['paused']=p
    if s is not None:S['speed']=s
class H(http.server.BaseHTTPRequestHandler):
    protocol_version='HTTP/1.1'
    def log_message(s,*a):pass
    def out(s,o,c=200):
        b=json.dumps(o).encode(); s.send_response(c); s.send_header('Content-Length',str(len(b))); s.end_headers(); s.wfile.write(b)
    def do_GET(s):
        if s.path=='/replay/playback': s.out(dict(length=S['length'],paused=S['paused'],seeking=False,speed=S['speed'],time=now()))
        elif s.path=='/replay/game': s.out(dict(processID=int(open('pid').read())))
        elif s.path=='/liveclientdata/playerlist': s.out([dict(team='ORDER',riotId='A#1',rawChampionName='Ahri')])
        else: s.out({},404)
    def do_POST(s):
        d=json.loads(s.rfile.read(int(s.headers['Content-Length'])))
        open('orders','a').write(json.dumps(d)+'\n'); seek(d.get('time'),d.get('paused'),d.get('speed')); s.do_GET()
srv=http.server.ThreadingHTTPServer(('127.0.0.1',2999),H)
c=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); c.load_cert_chain('c.pem','k.pem'); srv.socket=c.wrap_socket(srv.socket,server_side=True)
srv.serve_forever()
