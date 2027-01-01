using System.IO;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// Ties the marks to the replay that is open in League: gives the session the replay's marks and time, and
/// loads and saves them. Use it on the interface thread.
/// </summary>
internal sealed class ReplayLink(InkSession session, Func<Settings> settings, Action<string> tell) : IDisposable
{
    private static readonly TimeSpan LookAfter = TimeSpan.FromMilliseconds(250);

    /// <summary>A seek does not always land exactly. This close to the drawing asked for, we are at it.</summary>
    private static readonly TimeSpan AtTarget = TimeSpan.FromSeconds(1.5);

    private readonly ReplayFiles _files = new(Path.Combine(Log.Folder, "replays"));
    private LeagueReplay? _league;
    private ReplayDrawings? _drawings; // null while no replay is open
    private int _connection;
    private string? _fingerprint;
    private TimeSpan _lookAt;
    private bool _inView;
    private bool _resume;              // we paused the replay
    private TimeSpan? _target;         // the drawing last gone to
    private string _trouble = "";
    private (int Version, int Marks, int Drawings) _counted = (-1, 0, 0);
    private (string, bool, bool) _shown;

    /// <summary>The state shown on the toolbar or in Settings changed.</summary>
    public event Action? Changed;
    public event Action<string>? Problem;

    public bool IsConnected => _drawings is not null;

    public bool CanDelete => _drawings is { IsLoaded: true };

    /// <summary>The replay is open and not covered by another program.</summary>
    public bool IsInView => IsConnected && _inView;

    /// <summary>New marks belong to the replay right now.</summary>
    public bool IsKeeping => session.LiveInk.IsReplay;

    public string Status => _drawings is not { } d ? _league?.State.Status ?? "Not connected"
        : $"Connected. {Count(DrawingsIn(d.Ink))}"
          + (d.CannotBeSaved ? ". They cannot be saved" : d.Trouble.Length > 0 ? ". The file is busy, trying again" : d.IsLoaded ? "" : ". Recognizing the replay")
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
        else if (!wanted && _league is not null)
        {
            Close(now);
            _league.Dispose();
            _league = null;
        }
        Tick(now);
    }

    /// <summary>Finds out now, and not within <see cref="LookAfter"/>, whether the replay is covered.</summary>
    public void LookAgain(TimeSpan now)
    {
        if (!IsConnected) return;
        _lookAt = now;
        Tick(now);
    }

    public void Tick(TimeSpan now)
    {
        Follow(_league?.State, now);
        // Also while searching, so Settings shows what is going on.
        var shown = (Status, IsInView, IsKeeping);
        if (shown == _shown) return;
        _shown = shown;
        Changed?.Invoke();
    }

    private void Follow(ReplayState? state, TimeSpan now)
    {
        if (_drawings is not null && (state?.Connection ?? 0) != _connection && !Release(now)) return;
        if (state is not { IsConnected: true }) return;
        if (_drawings is null) Open(state, now);
        ReplayDrawings d = _drawings!;
        d.Length = state.Playback.Length;
        _fingerprint = state.Fingerprint;
        if (now >= _lookAt)
        {
            _lookAt = now + LookAfter;
            (_inView, Area? window) = LeagueWindow.Look(state.ProcessId);
            d.Window = window ?? d.Window;
        }
        if (d.Update(state.Fingerprint, now) && d.Ink.All.Count > 0)
        {
            bool moved = d is { SavedWindow: { } then, Window: { } here } && then != here;
            tell(moved ? "League's window has moved, so your drawings may be off" : $"Replay connected: {Count(DrawingsIn(d.Ink))}");
        }
        Report(d);
        session.UseReplay(_inView && settings().KeepWithReplay ? d.Ink : null, now);
        session.SetReplayTime(state.Time, state.Playback.IsRunning);
    }

    private void Open(ReplayState state, TimeSpan now)
    {
        _drawings = new ReplayDrawings(_files, now);
        _connection = state.Connection;
        _counted = (-1, 0, 0);
        _lookAt = now;
        _target = null;
        _resume = false;
        _trouble = "";
        tell("Replay connected");
    }

    private void Report(ReplayDrawings d)
    {
        if (d.Trouble == _trouble) return;
        _trouble = d.Trouble;
        if (_trouble.Length > 0) Log.Write("Drawings of a replay: " + _trouble);
        if (d.CannotBeSaved) Problem?.Invoke("The saved drawings of this replay are from a newer tailspen. New ones work, but are not saved.");
    }

    /// <summary>Saves, and lets go of the replay that was open.</summary>
    /// <returns>False if it has to be tried again: its marks are still on a frozen screen or under a board, or the file is busy.</returns>
    private bool Release(TimeSpan now)
    {
        ReplayDrawings d = _drawings!;
        bool saved = d.Finish(_fingerprint, now);
        Report(d);
        if (!session.UseReplay(null, now) || !saved) return false;
        if (d.HasUnsaved && !d.CannotBeSaved) Problem?.Invoke("The last drawings of this replay could not be saved.");
        _drawings = null;
        _inView = false;
        return true;
    }

    /// <summary>Saves and lets go, for quitting and disconnecting. Waits a moment if it has to.</summary>
    /// <returns>False if the last drawings could not be saved.</returns>
    public bool Close(TimeSpan now)
    {
        if (_drawings is not { } d) return true;
        _league?.Flush(TimeSpan.FromSeconds(0.5)); // the replay should go on if we paused it
        for (int i = 0; i < 20 && !d.Finish(_fingerprint, now); i++) Thread.Sleep(50);
        Release(now);
        return !d.HasUnsaved || d.CannotBeSaved; // the user already knows about the last one
    }

    public void DeleteDrawings() => _drawings?.Ink.DeleteAll();

    // --- Playing

    /// <summary>Pauses the replay for a freeze.</summary>
    /// <returns>False if no playing replay is in view, so something else may need pausing.</returns>
    public bool PauseForFreeze()
    {
        if (!IsInView || _league is null || _league.IsPaused) return false;
        _league.Pause();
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
        if (_drawings is null || _league?.State is not { IsConnected: true } state) return false;
        bool atTarget = _target is { } t && (state.Busy || state.Playback.Paused && (state.Time - t).Duration() < AtTarget);
        IReadOnlyList<TimeSpan> moments = Moments.Of(_drawings.Ink.All);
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
