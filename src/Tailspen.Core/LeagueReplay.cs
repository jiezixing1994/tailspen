using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tailspen.Core;

/// <summary>One look at the open replay. Never changes, so it can be read from any thread.</summary>
/// <param name="Connection">Another number means another replay was opened. 0 is none.</param>
/// <param name="ProcessId">League's process, or null if it did not say.</param>
/// <param name="Fingerprint">Recognizes the same replay another day, or null while unknown.</param>
/// <param name="Busy">A change we asked for has not taken effect yet.</param>
public sealed record ReplayState(int Connection, Playback Playback, long Taken, int? ProcessId, string? Fingerprint, bool Busy, string Status)
{
    public bool IsConnected => Connection != 0;

    /// <summary>A video that has ended and is not shared any more. It cannot be sent anywhere until it plays again.</summary>
    public bool Ended { get; init; }

    /// <summary>Two lengths this close are the same replay or video.</summary>
    public TimeSpan LengthSlack { get; init; } = ReplayFiles.LengthSlack;

    private static int _connections;

    /// <summary>Never the same twice, also not for two sources or after one was turned off and on.</summary>
    internal static int NewConnection() => Interlocked.Increment(ref _connections);

    public static ReplayState None(string status) => new(0, default, 0, null, null, false, status);
    public TimeSpan Time => Playback.TimeAfter(Stopwatch.GetElapsedTime(Taken));
}

/// <summary>
/// Reads and sets the time of the replay that is open in League, through Riot's Replay API on this computer.
/// https://developer.riotgames.com/docs/lol. League only offers it for replays, not during a live game.
/// </summary>
public sealed class LeagueReplay : IClock
{
    public const string Address = "https://127.0.0.1:2999/";

    private static readonly TimeSpan Searching = TimeSpan.FromSeconds(2), Following = TimeSpan.FromMilliseconds(100);

    /// <summary>League can go quiet during a long seek. That alone must not look like a closed replay.</summary>
    private readonly TimeSpan _patience;
    private const int RefusalsUntilLost = 3;

    private readonly HttpClient _http;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<string> _orders = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly Task _work;
    private volatile ReplayState _state;
    private volatile int _ordersOpen;
    private volatile bool _orderedPause;

    public LeagueReplay(string address = Address, TimeSpan? patience = null)
    {
        _patience = patience ?? TimeSpan.FromSeconds(10);
        var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        // League signs its own certificate. That is fine here, because the other end is always this computer.
        if (new Uri(address).IsLoopback) handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        _http = new HttpClient(handler) { BaseAddress = new Uri(address), Timeout = _patience };
        _state = ReplayState.None("Looking for an open replay");
        _work = Task.Run(RunAsync);
    }

    public ReplayState State => _ordersOpen > 0 && !_state.Busy ? _state with { Busy = true } : _state;

    public bool IsPaused => _ordersOpen > 0 ? _orderedPause : _state.Playback.Paused;

    public void Pause() => Order("""{"paused":true}""", pause: true);
    public void Play() => Order("""{"paused":false}""", pause: false);

    public void Show(TimeSpan time) => Order(JsonSerializer.Serialize(new { time = time.TotalSeconds, paused = true }), pause: true);

    private void Order(string json, bool pause)
    {
        _orderedPause = pause;
        Interlocked.Increment(ref _ordersOpen);
        _orders.Enqueue(json);
        _wake.Release();
    }

    public void Flush(TimeSpan limit) => SpinWait.SpinUntil(() => _ordersOpen == 0 || !_state.IsConnected, limit);

    private async Task RunAsync()
    {
        int refusals = 0;
        long answered = 0, asked = 0; // when the clock last answered, and when the players were last asked for
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                Playback now = await ReadPlaybackAsync();
                refusals = 0;
                answered = Stopwatch.GetTimestamp();
                ReplayState last = _state;
                if (!last.IsConnected || (now.Length - last.Playback.Length).Duration() > ReplayFiles.LengthSlack)
                {
                    asked = 0;
                    last = new ReplayState(ReplayState.NewConnection(), now, answered, await ReadProcessAsync(), null, false, "Connected");
                }
                _state = last with { Playback = now, Taken = answered, Busy = now.Seeking };

                if (_state.Fingerprint is null && (asked == 0 || Stopwatch.GetElapsedTime(asked) > Searching))
                {
                    asked = Stopwatch.GetTimestamp();
                    if (await ReadFingerprintAsync() is { } print) _state = _state with { Fingerprint = print };
                }
                if (!now.Seeking && _orders.TryDequeue(out string? order))
                {
                    try
                    {
                        using var content = new StringContent(order, Encoding.UTF8, "application/json");
                        using HttpResponseMessage reply = await _http.PostAsync("replay/playback", content, _stop.Token);
                        reply.EnsureSuccessStatusCode();
                        // The answer above is from before this order. Nobody should take it for the result.
                        Playback then = await ReadPlaybackAsync();
                        _state = _state with { Playback = then, Taken = Stopwatch.GetTimestamp(), Busy = then.Seeking };
                    }
                    finally { Interlocked.Decrement(ref _ordersOpen); }
                }
            }
            catch (Exception e) when (!_stop.IsCancellationRequested)
            {
                bool quiet = e is OperationCanceledException; // no answer in time
                refusals = quiet ? refusals : refusals + 1;
                bool lost = refusals >= RefusalsUntilLost || Stopwatch.GetElapsedTime(answered) >= _patience;
                if (lost || !_state.IsConnected)
                {
                    while (_orders.TryDequeue(out _)) Interlocked.Decrement(ref _ordersOpen);
                    _state = ReplayState.None(Explain(e));
                }
            }
            catch (Exception) { return; }

            try { await _wake.WaitAsync(_state.IsConnected ? Following : Searching, _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static string Explain(Exception e) => e switch
    {
        HttpRequestException { StatusCode: { } code } => $"League answered {(int)code} instead of a replay time. No replay seems to be open",
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError } => "Looking for an open replay",
        OperationCanceledException => "League did not answer in time",
        JsonException or KeyNotFoundException or InvalidOperationException or FormatException => "League's answer could not be understood",
        _ => "League could not be reached: " + e.Message,
    };

    private async Task<JsonDocument> ReadAsync(string path) => JsonDocument.Parse(await _http.GetByteArrayAsync(path, _stop.Token));

    private async Task<Playback> ReadPlaybackAsync()
    {
        using JsonDocument json = await ReadAsync("replay/playback");
        JsonElement r = json.RootElement;
        double time = r.GetProperty("time").GetDouble(), length = r.GetProperty("length").GetDouble();
        double speed = r.TryGetProperty("speed", out JsonElement s) ? s.GetDouble() : 1;
        bool seeking = r.TryGetProperty("seeking", out JsonElement k) && k.GetBoolean();
        if (length is not (> 0 and < 1e6) || !double.IsFinite(time) || Math.Abs(time) > 1e6 || !double.IsFinite(speed)) throw new FormatException("The replay is still loading.");
        return new(TimeSpan.FromSeconds(time), TimeSpan.FromSeconds(length), speed, r.GetProperty("paused").GetBoolean(), seeking);
    }

    /// <summary>Not everything League offers is certain to be there in a replay. The drawings work without it.</summary>
    private async Task<T?> OptionalAsync<T>(Func<Task<T?>> read)
    {
        try { return await read(); }
        catch (Exception e) when (!_stop.IsCancellationRequested &&
            e is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return default; }
    }

    private Task<int?> ReadProcessAsync() => OptionalAsync<int?>(async () =>
    {
        using JsonDocument json = await ReadAsync("replay/game");
        return json.RootElement.GetProperty("processID").GetInt32();
    });

    private Task<string?> ReadFingerprintAsync() => OptionalAsync<string>(async () =>
    {
        using JsonDocument json = await ReadAsync("liveclientdata/playerlist");
        return Fingerprint(json.RootElement);
    });

    /// <summary>From who played what on which side. Only this code is kept, not the names.</summary>
    internal static string? Fingerprint(JsonElement players)
    {
        if (players.ValueKind != JsonValueKind.Array || players.GetArrayLength() == 0) return null;
        List<string[]> who = [.. players.EnumerateArray().Select(p => new[] { Text(p, "team"), Text(p, "riotId", "summonerName"), Text(p, "rawChampionName", "championName") })];
        if (who.Any(p => p.Contains(""))) return null; // not filled in yet
        IEnumerable<string> lines = who.Select(p => string.Join('|', p));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines.Order(StringComparer.Ordinal)))))[..24].ToLowerInvariant();

        static string Text(JsonElement player, params string[] names)
        {
            foreach (string name in names)
                if (player.TryGetProperty(name, out JsonElement v) && v.GetString() is { Length: > 0 } text) return text;
            return "";
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _work.Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException) { }
        _http.Dispose();
    }
}
