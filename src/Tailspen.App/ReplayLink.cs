using System.Diagnostics;
using System.IO;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// Ties the marks to the replay or video the user is looking at: gives the session its marks and time, and
/// loads and saves them. Use it on the interface thread.
/// </summary>
internal sealed class ReplayLink : IDisposable
{
    private static readonly TimeSpan LookAfter = TimeSpan.FromMilliseconds(250);

    /// <summary>A seek does not always land exactly. This close to the drawing asked for, we are at it.</summary>
    private static readonly TimeSpan AtTarget = TimeSpan.FromSeconds(1.5);

    /// <summary>League or the browsers, with the drawings of what is open there. Both stay loaded, so looking from one to the other loses nothing.</summary>
    private sealed class Source(string name, string folder, Func<Source, TopWindow, bool> isWindow)
    {
        public readonly string Name = name;
        public readonly ReplayFiles Files = new(Path.Combine(Log.Folder, folder));
        public readonly Func<Source, TopWindow, bool> IsWindow = isWindow;
        public IClock? Clock;            // null while turned off
        public ReplayDrawings? Drawings; // null while nothing is open
        public int Connection;
        public string? Fingerprint;
        public TimeSpan? Target;         // the drawing last gone to
        public string Trouble = "";
        public (int Version, int Marks, int Drawings) Counted = (-1, 0, 0);

        public ReplayState? State => Clock?.State is { IsConnected: true } s && s.Connection == Connection ? s : null;

        /// <summary>Asked for many times a second, so it only counts again after a change.</summary>
        public int Count()
        {
            InkDocument ink = Drawings!.Ink;
            if (Counted.Version != ink.Version || Counted.Marks != ink.All.Count) Counted = (ink.Version, ink.All.Count, Moments.Of(ink.All).Count);
            return Counted.Drawings;
        }
    }

    private readonly InkSession _session;
    private readonly Func<Settings> _settings;
    private readonly Action<string> _tell;
    private readonly Source _league, _videos;
    private readonly Source[] _sources;
    private Source? _view;      // what the user is looking at
    private bool _elsewhere;    // the last mark was made beside it
    private (Source Source, ReplayState State)? _resume; // we paused this
    private TimeSpan _lookAt;
    private (string, string, bool, bool) _shown;

    public ReplayLink(InkSession session, Func<Settings> settings, Action<string> tell)
    {
        _session = session;
        _settings = settings;
        _tell = tell;
        _league = new("Replay", "replays", (s, w) => w.Process == s.Clock?.State.ProcessId);
        _videos = new("Video", "videos", (s, w) => s.Clock is WindowsMedia { Video: { } v } && w.Browser == v.App && VideoClock.IsTitleOf(w.Title, v.Name));
        _sources = [_league, _videos];
    }

    /// <summary>The state shown on the toolbar or in Settings changed.</summary>
    public event Action? Changed;
    public event Action<string>? Problem;

    public bool IsConnected => _sources.Any(s => s.Drawings is not null);

    /// <summary>The drawings that can be deleted now: "replay" or "video", or null.</summary>
    public string? CanDelete => _view?.Drawings is { IsLoaded: true } ? _view.Name.ToLowerInvariant() : null;

    /// <summary>A replay or video is open and not covered by another program.</summary>
    public bool IsInView => _view is not null;

    /// <summary>New marks belong to the replay or video right now.</summary>
    public bool IsKeeping => _session.LiveInk.IsReplay;

    /// <summary>League's window, if its replay is in view there. A browser's window says little about where its video is.</summary>
    public Area? PictureAt(InkPoint p) =>
        _view == _league && _view?.Drawings?.Window is { } w && p.X >= w.X && p.Y >= w.Y && p.X < w.X + w.Width && p.Y < w.Y + w.Height ? w : null;

    public string LeagueStatus => StatusOf(_league);
    public string VideoStatus => StatusOf(_videos);

    private string StatusOf(Source s) => s.Clock is null ? "Not connected" : s.Drawings is not { } d ? s.Clock.State.Status
        : $"Connected. {Count(s.Count())}"
          + (d.CannotBeSaved ? ". They cannot be saved" : d.Trouble.Length > 0 ? ". The file is busy, trying again" : d.IsLoaded ? "" : ". Recognizing it")
          + (_view == s ? "" : ". Something else is in view");

    private static string Count(int drawings) => drawings == 1 ? "1 drawing" : $"{drawings} drawings";

    public void ApplySettings(TimeSpan now)
    {
        Turn(_league, _settings().LeagueReplays, () => new LeagueReplay());
        Turn(_videos, _settings().Videos, () => new WindowsMedia());
        Tick(now);

        void Turn(Source s, bool wanted, Func<IClock> start)
        {
            if (wanted && s.Clock is null) s.Clock = start();
            else if (!wanted && s.Clock is not null)
            {
                Close([s], now);
                s.Clock.Dispose();
                s.Clock = null;
            }
        }
    }

    public void Tick(TimeSpan now) => Tick(now, pressed: false);

    /// <summary>Finds out now, and not within <see cref="LookAfter"/>, what the user is looking at.</summary>
    /// <param name="pressed">A mark starts at the mouse, so what lies there is what counts.</param>
    public void LookAgain(TimeSpan now, bool pressed)
    {
        if (!IsConnected) return;
        _lookAt = now;
        Tick(now, pressed);
    }

    private void Tick(TimeSpan now, bool pressed)
    {
        foreach (Source s in _sources) Follow(s, now);
        // A frozen screen belongs to what was in view when it froze.
        if (now >= _lookAt && !_session.HasFrozenScreen)
        {
            _lookAt = now + LookAfter;
            Look(pressed);
        }
        ReplayState? state = _view?.State;
        _session.UseReplay(state is not null && _settings().KeepWithReplay ? _view!.Drawings!.Ink : null, now);
        // The one shown can differ from the one in view while a mark or frozen screen holds on to it.
        if (state is not null && _session.LiveInk == _view!.Drawings!.Ink) _session.SetReplayTime(state.Time, state.Playback.IsRunning);

        // Also while searching, so Settings shows what is going on.
        var shown = (LeagueStatus, VideoStatus, IsInView, IsKeeping);
        if (shown == _shown) return;
        _shown = shown;
        Changed?.Invoke();
    }

    private void Follow(Source s, TimeSpan now)
    {
        ReplayState? state = s.Clock?.State;
        if (s.Drawings is not null && (state?.Connection ?? 0) != s.Connection && !Release(s, now)) return;
        if (state is not { IsConnected: true }) return;
        if (s.Drawings is null) Open(s, state, now);
        ReplayDrawings d = s.Drawings!;
        d.Length = state.Playback.Length;
        s.Fingerprint = state.Fingerprint;
        if (d.Update(state.Fingerprint, now) && d.Ink.All.Count > 0)
        {
            bool moved = d is { SavedWindow: { } then, Window: { } here } && then != here;
            _tell(moved ? "The window has moved, so your drawings may be off" : $"{s.Name} connected: {Count(s.Count())}");
        }
        Report(s);
    }

    private void Open(Source s, ReplayState state, TimeSpan now)
    {
        s.Drawings = new ReplayDrawings(s.Files, now) { LengthSlack = state.LengthSlack };
        s.Connection = state.Connection;
        s.Counted = (-1, 0, 0);
        s.Target = null;
        s.Trouble = "";
        s.Drawings.Window = TopWindows.All().Where(w => !w.Minimized && s.IsWindow(s, w)).Select(w => (Area?)w.Area).FirstOrDefault();
        _lookAt = now;
        // Videos come and go all day. They only speak up when they have drawings.
        if (s == _league) _tell("Replay connected");
    }

    /// <summary>Decides which of the two the user is looking at, if any.</summary>
    private void Look(bool pressed)
    {
        Source[] open = [.. _sources.Where(s => s.State is not null)];
        if (open.Length == 0)
        {
            _view = null;
            _elsewhere = false;
            return;
        }
        List<TopWindow> windows = TopWindows.All();
        foreach (Source s in open)
            if (windows.Where(w => !w.Minimized && s.IsWindow(s, w)).Select(w => (Area?)w.Area).FirstOrDefault() is { } area) s.Drawings!.Window = area;

        Source? under = open.FirstOrDefault(s => IsAt(s, Screens.Mouse));
        // League may not say which window is its own. Then it is taken to be there.
        if (under is null && open.Contains(_league) && !windows.Any(w => _league.IsWindow(_league, w))) under = _league;
        if (under is not null)
        {
            _view = under;
            _elsewhere = false;
        }
        else if (pressed)
        {
            // A slide on another monitor, for example. Stay there until the mouse comes back.
            _view = null;
            _elsewhere = true;
        }
        else
        {
            if (_view is not null && !IsUncovered(_view)) _view = null;
            if (_view is null && !_elsewhere) _view = open.FirstOrDefault(IsUncovered);
        }

        bool IsAt(Source s, (int, int) point) => windows.Where(w => w.Holds(point)).Take(1).Any(w => s.IsWindow(s, w));
        bool IsUncovered(Source s) => open.Contains(s) && windows.Where(w => !w.Minimized && s.IsWindow(s, w)).Take(1).Any(w => IsAt(s, w.Middle));
    }

    private void Report(Source s)
    {
        ReplayDrawings d = s.Drawings!;
        if (d.Trouble == s.Trouble) return;
        s.Trouble = d.Trouble;
        if (s.Trouble.Length > 0) Log.Write($"Drawings of a {s.Name.ToLowerInvariant()}: {s.Trouble}");
        if (d.CannotBeSaved) Problem?.Invoke("The saved drawings here are from a newer tailspen. New ones work, but are not saved.");
    }

    /// <summary>Saves, and lets go of what was open.</summary>
    /// <returns>False if it has to be tried again: its marks are still on a frozen screen or under a board, or the file is busy.</returns>
    private bool Release(Source s, TimeSpan now)
    {
        ReplayDrawings d = s.Drawings!;
        if (_view == s) _view = null;
        bool saved = d.Finish(s.Fingerprint, now);
        Report(s);
        if (_session.LiveInk == d.Ink && !_session.UseReplay(null, now) || !saved) return false;
        if (d.HasUnsaved && !d.CannotBeSaved) Problem?.Invoke("The last drawings could not be saved.");
        s.Drawings = null;
        return true;
    }

    /// <summary>Saves and lets go of everything, for quitting.</summary>
    /// <returns>False if the last drawings could not be saved.</returns>
    public bool Close(TimeSpan now) => Close(_sources, now);

    /// <summary>Waits a moment if it has to, but not once for each: the watchdog ends a program that hangs.</summary>
    private bool Close(Source[] sources, TimeSpan now)
    {
        Source[] open = [.. sources.Where(s => s.Drawings is not null)];
        ReplayDrawings[] drawings = [.. open.Select(s => s.Drawings!)];
        var clock = Stopwatch.StartNew();
        foreach (Source s in open) s.Clock?.Flush(TimeSpan.FromSeconds(Math.Max(0, 0.5 - clock.Elapsed.TotalSeconds))); // it should go on if we paused it
        while (clock.Elapsed < TimeSpan.FromSeconds(1.5) && open.Count(s => !s.Drawings!.Finish(s.Fingerprint, now)) > 0) Thread.Sleep(50);
        foreach (Source s in open) Release(s, now);
        return drawings.All(d => !d.HasUnsaved || d.CannotBeSaved); // the user already knows about the last one
    }

    /// <summary>Takes hold of the drawings in view now. Call the result once the user has confirmed: by then something else can be in view.</summary>
    public Action? DeleteDrawings()
    {
        if (_view is not { Drawings: { IsLoaded: true } drawings } s) return null;
        return () => { if (s.Drawings == drawings) drawings.Ink.DeleteAll(); };
    }

    // --- Playing

    /// <summary>Pauses the replay or video in view for a freeze.</summary>
    /// <returns>False if none is playing there, so something else may need pausing.</returns>
    public bool PauseForFreeze()
    {
        if (_view is not { State: { } state, Clock: { IsPaused: false } clock }) return false;
        clock.Pause();
        _resume = (_view, state);
        return true;
    }

    public void ResumeAfterFreeze()
    {
        // After a short error in Windows the same video has a new connection.
        if (_resume is { } r && r.Source.Clock?.State is { IsConnected: true } now && (now.Connection == r.State.Connection ||
            now.Fingerprint is not null && now.Fingerprint == r.State.Fingerprint && (now.Playback.Length - r.State.Playback.Length).Duration() <= now.LengthSlack)) r.Source.Clock.Play();
        _resume = null;
    }

    /// <summary>Leaves it paused.</summary>
    public void ForgetPause() => _resume = null;

    /// <summary>Goes to the next or previous drawing and pauses there.</summary>
    /// <param name="direction">1 for the next one, -1 for the previous one.</param>
    /// <returns>False if there is none.</returns>
    public bool GoToDrawing(int direction)
    {
        if (_view is not { State: { } state } s) return false;
        if (state.Ended)
        {
            _tell("The video has ended. Start it again first");
            return false;
        }
        bool atTarget = s.Target is { } t && (state.Busy || state.Playback.Paused && (state.Time - t).Duration() < AtTarget);
        IReadOnlyList<TimeSpan> moments = Moments.Of(s.Drawings!.Ink.All);
        int i = Moments.Find(moments, atTarget ? s.Target!.Value : state.Time, direction);
        if (i < 0)
        {
            _tell(moments.Count == 0 ? $"No drawings in this {s.Name.ToLowerInvariant()} yet" : direction > 0 ? "No later drawing" : "No earlier drawing");
            return false;
        }
        s.Target = moments[i];
        s.Clock!.Show(moments[i]);
        _tell($"Drawing {i + 1} of {moments.Count}, at {(int)moments[i].TotalMinutes}:{moments[i].Seconds:00}");
        return true;
    }

    public void Dispose()
    {
        foreach (Source s in _sources) s.Clock?.Dispose();
    }
}
