using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Tailspen.Core.Tests;

/// <summary>Against a stand-in that answers like League: HTTPS with a certificate it signed itself.</summary>
public sealed class LeagueReplayTests : IDisposable
{
    private readonly FakeLeague _league = new();
    private LeagueReplay? _replay;

    public void Dispose()
    {
        _replay?.Dispose();
        _league.Dispose();
    }

    private LeagueReplay Connect(double patience = 2)
    {
        _replay = new LeagueReplay(_league.Address, TimeSpan.FromSeconds(patience));
        Until(() => _replay.State.IsConnected, 8, () => _replay.State.Status);
        return _replay;
    }

    private static void Until(Func<bool> condition, double seconds = 8, Func<string>? status = null) =>
        Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(seconds)), "did not happen in time. " + status?.Invoke());

    [Fact]
    public void Reads_the_clock_the_process_and_who_played()
    {
        LeagueReplay r = Connect();
        Until(() => r.State.Fingerprint is not null);
        ReplayState s = r.State;
        Assert.Equal(4321, s.ProcessId);
        Assert.Equal(1800, s.Playback.Length.TotalSeconds);
        Assert.Equal(24, s.Fingerprint!.Length);
        Assert.InRange(s.Time.TotalSeconds, 100, 101);
    }

    [Fact]
    public void Pauses_plays_and_goes_to_a_time()
    {
        LeagueReplay r = Connect();
        r.Pause();
        Assert.True(r.State.Busy && r.IsPaused);
        Until(() => r.State is { Busy: false, Playback.Paused: true });
        r.Show(TimeSpan.FromSeconds(754.25));
        Until(() => r.State is { Busy: false, Playback.Time.TotalSeconds: 754.25 });
        r.Play();
        Assert.False(r.IsPaused);
        Until(() => r.State is { Busy: false, Playback.Paused: false });
        Assert.Equal(["""{"paused":true}""", """{"time":754.25,"paused":true}""", """{"paused":false}"""], _league.Orders);
    }

    [Fact]
    public void Waits_with_orders_while_league_is_seeking()
    {
        LeagueReplay r = Connect();
        _league.Seeking = true;
        Until(() => r.State.Busy);
        r.Play();
        Thread.Sleep(400);
        Assert.Empty(_league.Orders);
        _league.Seeking = false;
        Until(() => _league.Orders.Count == 1 && !r.State.Busy);
    }

    [Fact]
    public void A_slow_answer_does_not_lose_the_replay_but_a_closed_one_does()
    {
        LeagueReplay r = Connect(patience: 3);
        int connection = r.State.Connection;
        _league.Delay = 1500;
        Thread.Sleep(1700);
        Assert.Equal(connection, r.State.Connection);
        _league.Delay = 0;
        _league.Code = 404;
        Until(() => !r.State.IsConnected);
        Assert.Contains("404", r.State.Status);
        _league.Code = 200;
        Until(() => r.State.IsConnected);
        Assert.NotEqual(connection, r.State.Connection);
    }

    [Fact]
    public void Another_replay_is_another_connection()
    {
        LeagueReplay r = Connect();
        Until(() => r.State.Fingerprint is not null);
        (int connection, string? print) = (r.State.Connection, r.State.Fingerprint);
        _league.Players = """[{"team":"ORDER","riotId":"Someone#1","rawChampionName":"Ahri"}]""";
        _league.Length = 2400;
        Until(() => r.State.Connection != connection && r.State.Fingerprint is not null);
        Assert.NotEqual(print, r.State.Fingerprint);
    }

    [Fact]
    public void Works_without_the_player_list_and_keeps_asking_for_it()
    {
        _league.Players = "[]";
        LeagueReplay r = Connect();
        Thread.Sleep(300);
        Assert.Null(r.State.Fingerprint);
        _league.Players = """[{"team":"ORDER","riotId":"Someone#1","rawChampionName":"Ahri"}]""";
        Until(() => r.State.Fingerprint is not null);
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("{}")]
    [InlineData("""{"time":"1","length":5,"paused":true}""")]
    [InlineData("""{"time":0,"length":0,"paused":true}""")]
    public void A_strange_answer_is_not_a_replay(string answer)
    {
        _league.Playback = answer;
        _replay = new LeagueReplay(_league.Address);
        Until(() => _replay.State.Status.Contains("understood"));
        Assert.False(_replay.State.IsConnected);
    }

    [Fact]
    public void The_fingerprint_does_not_depend_on_the_order_and_waits_for_names()
    {
        static string? Print(string json) => LeagueReplay.Fingerprint(JsonDocument.Parse(json).RootElement);
        const string a = """{"team":"ORDER","riotId":"A#1","rawChampionName":"Ahri"}""", b = """{"team":"CHAOS","summonerName":"B","championName":"Zed"}""";
        Assert.Equal(Print($"[{a},{b}]"), Print($"[{b},{a}]"));
        Assert.NotEqual(Print($"[{a},{b}]"), Print($"[{a}]"));
        Assert.Null(Print("""[{"team":""}]"""));
        Assert.Null(Print("""{"error":1}"""));
        Assert.Null(Print($$"""[{{a}},{"team":"CHAOS","riotId":"","championName":""}]"""));
    }

    [Fact]
    public void Between_answers_the_time_moves_with_the_speed_but_not_for_long()
    {
        var p = new Playback(TimeSpan.FromSeconds(100), TimeSpan.FromSeconds(200), 8, false, false);
        Assert.Equal(100.8, p.TimeAfter(TimeSpan.FromSeconds(0.1)).TotalSeconds, 3);
        Assert.Equal(104, p.TimeAfter(TimeSpan.FromSeconds(9)).TotalSeconds, 3);
        Assert.Equal(100, (p with { Paused = true }).TimeAfter(TimeSpan.FromSeconds(0.1)).TotalSeconds);
        Assert.Equal(200, (p with { Time = TimeSpan.FromSeconds(199.9) }).TimeAfter(TimeSpan.FromSeconds(0.1)).TotalSeconds);
    }

    private sealed class FakeLeague : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly X509Certificate2 _certificate;
        private double _time = 100;
        private bool _paused;

        public volatile bool Seeking;
        public volatile int Delay, Code = 200, Length = 1800;
        public volatile string Players = """[{"team":"ORDER","riotId":"A#1","rawChampionName":"Ahri"},{"team":"CHAOS","riotId":"B#1","rawChampionName":"Zed"}]""";
        public volatile string? Playback;
        public ConcurrentQueue<string> Orders { get; } = new();
        public string Address { get; }

        public FakeLeague()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=rclient", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            _certificate = X509CertificateLoader.LoadPkcs12(request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1)).Export(X509ContentType.Pfx), null);
            _listener.Start();
            Address = $"https://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";
            _ = Task.Run(AcceptAsync); // away from the test, which blocks while it waits
        }

        private async Task AcceptAsync()
        {
            try { while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync()); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using (client)
                await using (var tls = new SslStream(client.GetStream()))
                {
                    await tls.AuthenticateAsServerAsync(_certificate);
                    using var reader = new StreamReader(tls, Encoding.ASCII);
                    while (await reader.ReadLineAsync() is { Length: > 0 } first)
                    {
                        int length = 0;
                        while (await reader.ReadLineAsync() is { Length: > 0 } header)
                            if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(header[15..]);
                        char[] body = new char[length];
                        if (length > 0) await reader.ReadBlockAsync(body); // would wait for more even if none is wanted
                        if (Delay > 0) await Task.Delay(Delay);
                        string answer = Answer(first.Split(' ')[0], first.Split(' ')[1], new string(body));
                        await tls.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 {Code} X\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(answer)}\r\n\r\n{answer}"));
                    }
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }

        private string Answer(string method, string path, string body)
        {
            if (path == "/replay/game") return """{"processID":4321}""";
            if (path == "/liveclientdata/playerlist") return Players;
            if (method == "POST")
            {
                Orders.Enqueue(body);
                using JsonDocument order = JsonDocument.Parse(body);
                if (order.RootElement.TryGetProperty("time", out JsonElement t)) _time = t.GetDouble();
                if (order.RootElement.TryGetProperty("paused", out JsonElement p)) _paused = p.GetBoolean();
            }
            return Playback ?? JsonSerializer.Serialize(new { length = (double)Length, paused = _paused, seeking = Seeking, speed = 1.0, time = _time });
        }

        public void Dispose()
        {
            _listener.Dispose();
            _certificate.Dispose();
        }
    }
}
