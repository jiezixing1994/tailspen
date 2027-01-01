using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Tailspen.Core;
using Windows.Media.Control;
using Player = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Tailspen.App;

/// <summary>
/// The video that is open in a browser, through the same Windows feature as the media keys. One background
/// loop makes every call, because a closing browser can keep one waiting.
/// </summary>
internal sealed class WindowsMedia : IClock
{
    private static readonly TimeSpan Following = TimeSpan.FromMilliseconds(100), Searching = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(2), SeekLimit = TimeSpan.FromSeconds(2), SeekClose = TimeSpan.FromSeconds(1);

    private sealed record Order(SharedMedia Video, bool? Play, TimeSpan? Time);

    private readonly VideoClock _clock = new();
    private readonly ConcurrentQueue<Order> _orders = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly Task _work;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private volatile ReplayState _state = ReplayState.None("Looking for a video");
    private volatile SharedMedia? _video;
    private volatile int _ordersOpen;
    private volatile bool _orderedPause;
    private string _trouble = "";

    public WindowsMedia() => _work = Task.Run(RunAsync);

    public ReplayState State => _ordersOpen > 0 && !_state.Busy ? _state with { Busy = true } : _state;
    public bool IsPaused => _ordersOpen > 0 ? _orderedPause : _state.Playback.Paused;

    /// <summary>The video that is followed.</summary>
    public SharedMedia? Video => _video;

    public void Pause() => Ask(play: false, null);
    public void Play() => Ask(play: true, null);
    public void Show(TimeSpan time) => Ask(play: false, time);

    private void Ask(bool play, TimeSpan? time)
    {
        if (_video is not { } video) return;
        _orderedPause = !play;
        Interlocked.Increment(ref _ordersOpen);
        _orders.Enqueue(new(video, play, time));
        _wake.Release();
    }

    public void Flush(TimeSpan limit) => SpinWait.SpinUntil(() => _ordersOpen == 0, limit);

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            bool any = false;
            try
            {
                List<(Player Player, SharedMedia Media)> shared = await ReadAsync();
                any = shared.Count > 0;
                _state = _clock.Update([.. shared.Select(s => s.Media)], any || _clock.Video is not null ? TopWindows.Browsers() : [], Stopwatch.GetTimestamp());
                _video = _clock.Video;
                while (_orders.TryDequeue(out Order? order))
                {
                    try { await DoAsync(order); }
                    finally { Interlocked.Decrement(ref _ordersOpen); }
                }
            }
            catch (Exception e)
            {
                // A browser that closes takes its part of the list with it. Start afresh.
                _manager = null;
                if (e.Message != _trouble) Log.Write("Reading the video's time failed: " + e);
                _trouble = e.Message;
                while (_orders.TryDequeue(out _)) Interlocked.Decrement(ref _ordersOpen);
                // The video stays for a moment, as it does in any short gap.
                _state = _clock.Update([], TopWindows.Browsers(), Stopwatch.GetTimestamp());
                _video = _clock.Video;
            }
            try { await _wake.WaitAsync(any || _state.IsConnected ? Following : Searching, _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task<List<(Player, SharedMedia)>> ReadAsync()
    {
        _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(CallLimit);
        var found = new List<(Player, SharedMedia)>();
        foreach (Player p in _manager.GetSessions()) // fresh ones each time: an old one may belong to a closed browser
        {
            try
            {
                if (await ReadAsync(p) is { } media) found.Add((p, media));
            }
            catch (Exception e) when (e is COMException or UnauthorizedAccessException or TimeoutException)
            {
                // Normal for a moment while a browser opens or closes. The others can still be read.
                if (e.Message != _trouble) Log.Write("A browser did not say what it plays: " + e.Message);
                _trouble = e.Message;
            }
        }
        return found;
    }

    private static async Task<SharedMedia?> ReadAsync(Player p)
    {
        if (Browser(p.SourceAppUserModelId) is not { } app) return null;
        var names = await p.TryGetMediaPropertiesAsync().AsTask().WaitAsync(CallLimit);
        var info = p.GetPlaybackInfo();
        var time = p.GetTimelineProperties();
        bool playing = info.PlaybackStatus == Status.Playing;
        double speed = info.PlaybackRate ?? 1;
        // Browsers share a position only when something changes. From there it moves on by itself.
        TimeSpan age = playing ? DateTimeOffset.Now - time.LastUpdatedTime : TimeSpan.Zero;
        return new SharedMedia(app, names?.Title ?? "", names?.Artist ?? "", time.Position + age * speed, time.EndTime - time.StartTime, speed, playing, info.Controls.IsPlaybackPositionEnabled);
    }

    /// <summary>The browsers whose clock was measured. They name the window after the tab, which tells us where the video is.</summary>
    private static string? Browser(string id) =>
        id.StartsWith("Chrome", StringComparison.OrdinalIgnoreCase) ? "chrome" : id.StartsWith("MSEdge", StringComparison.OrdinalIgnoreCase) ? "msedge" : null;

    private async Task DoAsync(Order order)
    {
        // A browser shares one video or song at a time. Another tab may have taken over since this was asked.
        if (await FindAsync(order.Video) is not { } found) return;
        bool playing = found.Media.Playing;
        if (order.Play == false && playing && !await found.Player.TryPauseAsync().AsTask().WaitAsync(CallLimit)) Log.Write("The browser did not pause the video.");
        if (order.Time is { } target && !await found.Player.TryChangePlaybackPositionAsync(target.Ticks).AsTask().WaitAsync(CallLimit)) Log.Write("The browser did not go to the drawing.");
        if (order.Play == true && !playing && !await found.Player.TryPlayAsync().AsTask().WaitAsync(CallLimit)) Log.Write("The browser did not play the video.");

        // The browser says yes before anything has happened. Nobody should take the old time for the result.
        var waiting = Stopwatch.StartNew();
        while (waiting.Elapsed < SeekLimit && !_stop.IsCancellationRequested)
        {
            if (await FindAsync(order.Video) is not { } now) return;
            bool there = order.Time is not { } t || (now.Media.Position - t).Duration() < SeekClose;
            if (there && now.Media.Playing == (order.Play ?? now.Media.Playing))
            {
                _state = _clock.Update([now.Media], TopWindows.Browsers(), Stopwatch.GetTimestamp());
                return;
            }
            await Task.Delay(30);
        }
    }

    private async Task<(Player Player, SharedMedia Media)?> FindAsync(SharedMedia video)
    {
        foreach ((Player player, SharedMedia media) in await ReadAsync())
            if (media.App == video.App && media.Name == video.Name && media.Artist == video.Artist && (media.Length - video.Length).Duration() <= ReplayFiles.LengthSlack) return (player, media);
        return null;
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _work.Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException) { }
    }
}
