using System.IO;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// Ties the marks to the replay that is open in League: gives the session the replay's marks and time, and
/// loads and saves them. Use it on the interface thread.
/// </summary>
internal sealed class ReplayLink(InkSession session, Func<Settings> settings, Action<string> tell) : IDisposable
{
    private static readonly TimeSpan SaveAfter = TimeSpan.FromSeconds(1), LookAfter = TimeSpan.FromMilliseconds(250);

    /// <summary>A seek does not always land exactly. This close to the drawing asked for, we are at it.</summary>
    private static readonly TimeSpan AtTarget = TimeSpan.FromSeconds(1.5);

    private readonly ReplayFiles _files = new(Path.Combine(Log.Folder, "replays"));
    private LeagueReplay? _league;
    private ReplayState? _state;      // what League said at the last tick
    private InkDocument? _ink;        // null while no replay is open
    private int _connection;
    private string? _file;            // null until the replay is recognized and its drawings are loaded
    private bool _mayNotSave;         // the file could not be opened, so it must not be replaced
    private int _savedVersion;
    private TimeSpan _saveAt = TimeSpan.MaxValue;
    private TimeSpan _lookAt;
    private bool _inView;
    private bool _resume;             // we paused the replay
    private TimeSpan? _target;        // the drawing last gone to
    private Area? _window;
    private TimeSpan _length;
    private (int Version, int Marks, int Drawings) _counted = (-1, 0, 0);
    private (string, bool, bool) _shown;

    /// <summary>The state shown on the toolbar or in Settings changed.</summary>
    public event Action? Changed;
    public event Action<string>? Problem;

    public bool IsConnected => _ink is not null;

    /// <summary>The replay is open and not covered by another program.</summary>
    public bool IsInView => IsConnected && _inView;

    /// <summary>New marks belong to the replay right now.</summary>
    public bool IsKeeping => session.LiveInk.IsReplay;

    public string Status => _ink is not { } ink ? _league?.State.Status ?? "Off"
        : $"Connected. {Count(DrawingsIn(ink))}" + (_mayNotSave ? ". They cannot be saved" : _file is null ? ". Not saved: League has not said which replay this is" : "")
          + (_inView ? "" : ". Another program covers the replay");

    /// <summary>Asked for many times a second, so it only counts again after a change.</summary>
    private int DrawingsIn(InkDocument ink)
    {
        if (_counted.Version != ink.Version || _counted.Marks != ink.All.Count) _counted = (ink.Version, ink.All.Count, Moments.Of(ink.All).Count);
        return _counted.Drawings;
    }

    private static string Count(int drawings) => drawings == 1 ? "1 drawing" : $"{drawings} drawings";

    public void ApplySettings(TimeSpan now)
    {
        bool wanted = settings().LeagueReplays;
        if (wanted && _league is null) _league = new LeagueReplay();
        else if (!wanted && _league is not null) Disconnect(now);
        Tick(now);
    }

    public void Tick(TimeSpan now)
    {
        _state = _league?.State;
        if (_ink is not null && (_state?.Connection ?? 0) != _connection && !Release(now)) return; // a frozen screen still shows it
        if (_state is { IsConnected: true } state)
        {
            if (_ink is null) Open(state, now);
            _length = state.Playback.Length;
            if (_file is null && !_mayNotSave && state.Fingerprint is not null) Recognize(state);
            if (now >= _lookAt)
            {
                _lookAt = now + LookAfter;
                (_inView, Area? window) = LeagueWindow.Look(state.ProcessId);
                _window = window ?? _window;
            }
            session.UseReplay(_inView && settings().KeepWithReplay ? _ink : null, now);
            session.SetReplayTime(state.Time, state.Playback.IsRunning);
            if (_ink!.Version != _savedVersion && _saveAt == TimeSpan.MaxValue) _saveAt = now + SaveAfter;
            if (now >= _saveAt) Save();
        }
        // Also while searching, so Settings shows what is going on.
        var shown = (Status, IsInView, IsKeeping);
        if (shown == _shown) return;
        _shown = shown;
        Changed?.Invoke();
    }

    private void Open(ReplayState state, TimeSpan now)
    {
        _ink = new InkDocument(fades: false, replay: true);
        _connection = state.Connection;
        _file = null;
        _mayNotSave = false;
        _savedVersion = 0;
        _counted = (-1, 0, 0);
        _saveAt = TimeSpan.MaxValue;
        _lookAt = now;
        _target = null;
        _window = null;
        _resume = false;
        tell("Replay connected");
    }

    /// <summary>Loads the drawings of this replay. Nothing is saved before, or an older file could be lost.</summary>
    private void Recognize(ReplayState state)
    {
        try
        {
            string file = _files.PathFor(state.Fingerprint!, state.Playback.Length);
            (IReadOnlyList<Stroke> strokes, Area? window) = ReplayFiles.Load(file);
            _ink!.Load(strokes);
            _file = file;
            if (strokes.Count == 0) return;
            _window ??= LeagueWindow.Look(state.ProcessId).Window;
            bool moved = window is { } then && _window is { } here && then != here;
            tell(moved ? "League's window has moved, so your drawings may be off" : $"Replay connected: {Count(Moments.Of(strokes).Count)}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _mayNotSave = true;
            Log.Write("Could not open the drawings of a replay: " + e);
            Problem?.Invoke("The saved drawings of this replay could not be opened. New ones work, but are not saved.");
        }
    }

    private void Save()
    {
        _saveAt = TimeSpan.MaxValue;
        if (_ink is null || _file is null || _ink.Version == _savedVersion) return;
        try
        {
            ReplayFiles.Save(_file, _ink.All, _length, _window);
            _savedVersion = _ink.Version;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Tried again a second later, because a virus scanner may hold the file for a moment.
            Log.Write("Could not save the drawings of a replay: " + e);
        }
    }

    /// <summary>Lets go of the replay that was open.</summary>
    /// <returns>False if its marks are still on a frozen screen or under a board.</returns>
    private bool Release(TimeSpan now)
    {
        if (!session.UseReplay(null, now)) return false;
        Save();
        if (_file is not null && _ink!.Version != _savedVersion) Problem?.Invoke("The last drawings of this replay could not be saved.");
        _ink = null;
        _inView = false;
        return true;
    }

    private void Disconnect(TimeSpan now)
    {
        Close(now);
        _league?.Dispose();
        _league = null;
    }

    /// <summary>Saves and lets go. Call when the live screen is showing.</summary>
    public void Close(TimeSpan now)
    {
        if (_ink is null) return;
        _league?.Flush(TimeSpan.FromSeconds(1)); // the replay should go on if we paused it
        Release(now);
    }

    public void DeleteDrawings()
    {
        _ink?.DeleteAll();
    }

    // --- Playing

    /// <summary>Pauses the replay for a freeze.</summary>
    /// <returns>False if no playing replay is in view, so something else may need pausing.</returns>
    public bool PauseForFreeze()
    {
        if (!IsInView || _state is not { Playback.Paused: false }) return false;
        _league!.Pause();
        return _resume = true;
    }

    public void ResumeAfterFreeze()
    {
        if (_resume) _league?.Play();
        _resume = false;
    }

    /// <summary>Leaves the replay paused.</summary>
    public void ForgetPause() => _resume = false;

    /// <summary>Goes to the next or previous drawing and pauses there.</summary>
    /// <param name="direction">1 for the next one, -1 for the previous one.</param>
    /// <returns>False if there is none.</returns>
    public bool GoToDrawing(int direction)
    {
        if (_ink is null || _league?.State is not { IsConnected: true } state) return false;
        bool atTarget = _target is { } t && (state.Busy || state.Playback.Paused && (state.Time - t).Duration() < AtTarget);
        IReadOnlyList<TimeSpan> moments = Moments.Of(_ink.All);
        int i = Moments.Find(moments, atTarget ? _target!.Value : state.Time, direction);
        if (i < 0)
        {
            tell(moments.Count == 0 ? "No drawings in this replay yet" : direction > 0 ? "No later drawing" : "No earlier drawing");
            return false;
        }
        _target = moments[i];
        _league.Show(moments[i]);
        tell($"Drawing {i + 1} of {moments.Count}, at {(int)moments[i].TotalMinutes}:{moments[i].Seconds:00}");
        return true;
    }

    public void Dispose() => _league?.Dispose();
}

/// <summary>Finds out whether the user is looking at League or at something in front of it.</summary>
internal static class LeagueWindow
{
    /// <param name="processId">League's process as League itself reported it. Its window is found by that; the process is never opened.</param>
    /// <returns>In view also when it cannot be found, because then an open replay is the best guess.</returns>
    public static (bool InView, Area? Window) Look(int? processId)
    {
        if (processId is not { } league) return (true, null);
        var inFront = new List<Native.RECT>();
        Native.RECT? found = null;
        bool minimized = false;
        Native.EnumWindows((window, _) => // from front to back
        {
            if (!Native.IsWindowVisible(window)) return true;
            Native.GetWindowThreadProcessId(window, out uint process);
            if (process == Environment.ProcessId) return true;
            if (Native.IsIconic(window))
            {
                minimized |= process == league;
                return true;
            }
            if (!Native.GetWindowRect(window, out Native.RECT r) || r.Right - r.Left < 200 || r.Bottom - r.Top < 200) return true;
            if (process == league)
            {
                found = r;
                return false;
            }
            // Overlays such as those of Discord or a graphics card let clicks through and hide nothing.
            bool seeThrough = (Native.GetWindowLongPtr(window, Native.GWL_EXSTYLE) & Native.WS_EX_TRANSPARENT) != 0;
            bool hidden = Native.DwmGetWindowAttribute(window, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
            if (!seeThrough && !hidden) inFront.Add(r);
            return true;
        }, 0);
        if (found is not { } f) return (!minimized, null);
        int x = (f.Left + f.Right) / 2, y = (f.Top + f.Bottom) / 2;
        return (!inFront.Any(r => x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom), new Area(f.Left, f.Top, f.Right - f.Left, f.Bottom - f.Top));
    }
}
