using System.IO; using System.Diagnostics; using System.Globalization; using System.Runtime.InteropServices; using System.Text; using System.Windows; using System.Windows.Controls; using System.Windows.Media;
using Windows.Media.Control;
using S = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
static class P {
 [DllImport("user32")] static extern nint GetDC(nint h); [DllImport("user32")] static extern int ReleaseDC(nint h,nint d); [DllImport("gdi32")] static extern uint GetPixel(nint d,int x,int y);
 [DllImport("gdi32")] static extern nint CreateSolidBrush(uint c); [DllImport("user32")] static extern int FillRect(nint d,ref R r,nint b); [DllImport("gdi32")] static extern bool GdiFlush(); [DllImport("dwmapi")] static extern int DwmFlush();
 [DllImport("user32")] static extern bool EnumWindows(EP p,nint l); delegate bool EP(nint h,nint l); [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint h,StringBuilder s,int n); [DllImport("user32")] static extern bool IsWindowVisible(nint h); [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h,out uint p);
 [DllImport("gdi32")] static extern int GetDeviceCaps(nint d,int i); [DllImport("user32")] static extern bool EnumDisplaySettings(string d,int m,ref DM dm); [DllImport("user32",CharSet=CharSet.Ansi)] static extern bool EnumDisplayDevices(string d,uint i,ref DD dd,uint f);
 [StructLayout(LayoutKind.Sequential)] struct R{public int L,T,Ri,B;}
 [StructLayout(LayoutKind.Sequential)] struct DM{[MarshalAs(UnmanagedType.ByValArray,SizeConst=220)] public byte[] b;}
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Ansi)] struct DD{public int cb;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Name;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Desc;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Id;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Key;}
 static void W(string s)=>Console.WriteLine("PROBE "+s);
 static bool Red(int x,int y){var d=GetDC(0);uint c=GetPixel(d,x,y);ReleaseDC(0,d);return (c&0xff)>180&&(c>>8&0xff)<130;}
 [STAThread] static int Main(string[] a){ CultureInfo.DefaultThreadCurrentCulture=CultureInfo.InvariantCulture; if(a[0]=="speed") Speed(); else Media(a[1]).GetAwaiter().GetResult(); return 0; }
 static string Stat(List<double> t){t.Sort();return $"n {t.Count} half {t[t.Count/2]:F1} 95% {t[(int)(t.Count*.95)]:F1} max {t[^1]:F1} ms";}
 static void Speed(){
  var dd=new DD{cb=Marshal.SizeOf<DD>()}; for(uint i=0;EnumDisplayDevices(null,i,ref dd,0);i++) if((dd.Flags&1)!=0) W("display "+dd.Desc);
  var dc=GetDC(0); W($"refresh rate reported {GetDeviceCaps(dc,116)} Hz; WPF tier {RenderCapability.Tier>>16}; processors {Environment.ProcessorCount}");
  var t=new List<double>(); for(int i=0;i<60;i++){var s=Stopwatch.StartNew();DwmFlush();t.Add(s.Elapsed.TotalMilliseconds);} W("one screen refresh (DwmFlush): "+Stat(t));
  var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
  (Window w,Canvas c,Border b) Make(bool trans,double x,double y,double ww,double h,bool top){var c=new Canvas{Background=trans?new SolidColorBrush(Color.FromArgb(1,0,0,0)):Brushes.White};var b=new Border{Width=14,Height=14,Background=Brushes.Red};c.Children.Add(b);Canvas.SetLeft(b,-50);
    var w=new Window{WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,AllowsTransparency=trans,Background=Brushes.Transparent,Left=x,Top=y,Width=ww,Height=h,Topmost=top,Content=c,ShowActivated=false};if(!trans)w.Background=Brushes.White;w.Show();return(w,c,b);}
  app.Startup+=(_,_)=>{ var back=Make(false,0,0,1024,768,true); var hwnd=new System.Windows.Interop.WindowInteropHelper(back.w).Handle;
   new Thread(()=>{ Thread.Sleep(1500);
    t=new();for(int i=0;i<200;i++){var s=Stopwatch.StartNew();Red(5,5);t.Add(s.Elapsed.TotalMilliseconds);} W("reading one pixel, idle screen: "+Stat(t));
    void Run(string n,double ox,double oy,Canvas c,Border b){var l=new List<double>();for(int i=0;i<100;i++){int x=40+(i*37)%220,y=40+(i*53)%220;var s=Stopwatch.StartNew();app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,()=>{Canvas.SetLeft(b,x-7-ox);Canvas.SetTop(b,y-7-oy);});while(!Red(x,y)&&s.ElapsedMilliseconds<500);l.Add(s.Elapsed.TotalMilliseconds);Thread.Sleep(i%17);}W(n+": "+Stat(l));}
    Run("WPF ordinary window",0,0,back.c,back.b);
    var small=app.Dispatcher.Invoke(()=>Make(true,20,20,300,300,true)); Thread.Sleep(500); Run("WPF see-through window 300x300",20,20,small.c,small.b); app.Dispatcher.Invoke(small.w.Close);
    var big=app.Dispatcher.Invoke(()=>Make(true,0,0,1024,768,true)); Thread.Sleep(500); Run("WPF see-through window, whole screen",0,0,big.c,big.b); app.Dispatcher.Invoke(big.w.Close);
    Thread.Sleep(500); // floor: no WPF at all, GDI straight on a window of another kind
    var f=app.Dispatcher.Invoke(()=>{var h=new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("gdi"){WindowStyle=unchecked((int)0x90000000),ExtendedWindowStyle=8,PositionX=0,PositionY=0,Width=400,Height=400});return h;}); Thread.Sleep(300);
    nint red=CreateSolidBrush(0x0000ff),white=CreateSolidBrush(0xffffff),d=GetDC(f.Handle); var g=new List<double>();
    for(int i=0;i<100;i++){int x=40+(i*37)%220,y=40+(i*53)%220;var all=new R{L=0,T=0,Ri=400,B=400};FillRect(d,ref all,white);GdiFlush();DwmFlush();DwmFlush();DwmFlush();var r=new R{L=x-7,T=y-7,Ri=x+7,B=y+7};var s=Stopwatch.StartNew();FillRect(d,ref r,red);GdiFlush();while(!Red(x,y)&&s.ElapsedMilliseconds<500);g.Add(s.Elapsed.TotalMilliseconds);Thread.Sleep(i%17);} W("no WPF, drawn directly (the floor): "+Stat(g));
    app.Dispatcher.Invoke(app.Shutdown); }){IsBackground=true}.Start(); };
  app.Run(); }
 static (double c,double ms,string st)? Truth(){string f=null;EnumWindows((h,_)=>{if(IsWindowVisible(h)){var b=new StringBuilder(400);GetWindowText(h,b,400);if(b.ToString().StartsWith("T|"))f=b.ToString();}return true;},0);if(f==null)return null;var p=f.Split('|',' ');return p.Length<4?null:(double.Parse(p[1]),double.Parse(p[2]),p[3]);}
 static void Titles(){EnumWindows((h,_)=>{if(IsWindowVisible(h)){var b=new StringBuilder(400);GetWindowText(h,b,400);GetWindowThreadProcessId(h,out uint p);string n="?";try{n=Process.GetProcessById((int)p).ProcessName;}catch{} if(b.Length>0&&n is "chrome" or "msedge" or "firefox")W($"   window {n}: \"{b}\"");}return true;},0);}
 static double Now(S s){var t=s.GetTimelineProperties();var i=s.GetPlaybackInfo();double p=t.Position.TotalSeconds;if(i.PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)p+=(DateTimeOffset.Now-t.LastUpdatedTime).TotalSeconds*(i.PlaybackRate??1);return p;}
 static async Task Dump(S s,string n){var t=s.GetTimelineProperties();var i=s.GetPlaybackInfo();string ti="?",ar="?";try{var m=await s.TryGetMediaPropertiesAsync();ti=m.Title;ar=m.Artist;}catch(Exception e){ti="ERR "+e.Message;}W($"   {n}: app {s.SourceAppUserModelId} title \"{ti}\" artist \"{ar}\" {i.PlaybackStatus} pos {t.Position.TotalSeconds:F2} end {t.EndTime.TotalSeconds:F3} updated {(DateTimeOffset.Now-t.LastUpdatedTime).TotalSeconds:F1}s ago rate {i.PlaybackRate} canSeek {i.Controls.IsPlaybackPositionEnabled} canPause {i.Controls.IsPauseEnabled}");}
 static async Task Media(string dir){
  string pf=@"C:\Program Files",x86=@"C:\Program Files (x86)"; var b=new (string n,string exe)[]{("chrome",pf+@"\Google\Chrome\Application\chrome.exe"),("edge",x86+@"\Microsoft\Edge\Application\msedge.exe"),("firefox",pf+@"\Mozilla Firefox\firefox.exe")};
  string U(string f)=>new Uri(Path.Combine(dir,f)).AbsoluteUri; var mgr=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
  foreach(var (n,exe) in b){ if(!File.Exists(exe)){W(n+" is not installed");continue;} W($"== {n} {FileVersionInfo.GetVersionInfo(exe).ProductVersion}");
   foreach(var (what,url) in new[]{("page",U("page.html")),("file",U("my lesson.mp4")),("youtube","https://www.youtube.com/watch?v=aqz-KE-bpKQ")}){
    string prof=Path.Combine(Path.GetTempPath(),"p"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(prof);
    if(n=="firefox")File.WriteAllText(Path.Combine(prof,"user.js"),"user_pref(\"media.autoplay.default\",0);user_pref(\"media.autoplay.blocking_policy\",0);user_pref(\"browser.aboutwelcome.enabled\",false);user_pref(\"datareporting.policy.dataSubmissionEnabled\",false);user_pref(\"browser.shell.checkDefaultBrowser\",false);");
    var p=Process.Start(new ProcessStartInfo(exe,n=="firefox"?$"-no-remote -profile \"{prof}\" \"{url}\"":$"--user-data-dir=\"{prof}\" --no-first-run --no-default-browser-check --autoplay-policy=no-user-gesture-required \"{url}\""));
    try{ S s=null; for(int i=0;i<30&&s==null;i++){await Task.Delay(500);s=mgr.GetSessions().FirstOrDefault(q=>q.GetPlaybackInfo().PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);} W($" -- {n}, {what}"); await Task.Delay(1500); Titles();
     if(s==null){W("   nothing is shared; sessions "+mgr.GetSessions().Count);foreach(var q in mgr.GetSessions())await Dump(q,"idle");continue;}
     await Dump(s,"playing"); int ev=0; s.TimelinePropertiesChanged+=(_,_)=>ev++; var er=new List<double>(); for(int i=0;i<20;i++){await Task.Delay(200);if(Truth() is {} t)er.Add(Now(s)-(t.c+(DateTimeOffset.Now.ToUnixTimeMilliseconds()-t.ms)/1000));}
     W($"   updates in 4 s: {ev}"+(er.Count>0?$"; shared time minus real time: {er.Min():F3} to {er.Max():F3} s":"")); await Dump(s,"after 4 s");
     W("   pause accepted "+await s.TryPauseAsync());await Task.Delay(700);await Dump(s,"paused");if(Truth() is {} t1)W($"   real {t1.c:F3} {t1.st}");
     var w=Stopwatch.StartNew();W("   seek to 20.5 accepted "+await s.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(20.5).Ticks));for(int i=0;i<40&&Math.Abs(s.GetTimelineProperties().Position.TotalSeconds-20.5)>1;i++)await Task.Delay(50);W($"   seen after {w.ElapsedMilliseconds} ms");await Task.Delay(500);await Dump(s,"after seek");if(Truth() is {} t2)W($"   real {t2.c:F3} {t2.st}");
     W("   play accepted "+await s.TryPlayAsync());await Task.Delay(1000);await Dump(s,"resumed");if(Truth() is {} t3)W($"   real {t3.c+(DateTimeOffset.Now.ToUnixTimeMilliseconds()-t3.ms)/1000:F3} shared {Now(s):F3}");
    }catch(Exception e){W("   ERROR "+e);}finally{try{p.Kill(true);}catch{} foreach(var q in Process.GetProcessesByName(n=="edge"?"msedge":n))try{q.Kill();}catch{} await Task.Delay(2000);}
   }}}
}
