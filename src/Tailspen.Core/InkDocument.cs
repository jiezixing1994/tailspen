namespace Tailspen.Core;

/// <summary>
/// The marks on one surface, with undo and redo. The document of a replay holds the marks of the whole replay
/// and shows those that belong to the current replay time.
/// </summary>
/// <param name="fades">True for the live screen. False where marks stay until the user leaves.</param>
/// <param name="replay">True if the marks belong to moments in a replay.</param>
public sealed class InkDocument(bool fades, bool replay = false)
{
    /// <summary>On a replay: undo still reaches a change this long after its marks went out of sight.</summary>
    public static readonly TimeSpan UndoReach = TimeSpan.FromSeconds(10);

    /// <summary>On a replay: how long a mark shows if it was drawn on a still with fading off. It should not cover the rest of the replay.</summary>
    public static readonly TimeSpan StillShow = TimeSpan.FromSeconds(3);

    /// <summary>On a replay: clearing a mark that stays ends it here. A newer one was a slip and goes completely.</summary>
    private static readonly TimeSpan EndInsteadOfRemove = TimeSpan.FromSeconds(1);

    /// <summary>One undo step.</summary>
    /// <param name="Ended">Marks that now stop at <paramref name="EndedAt"/>, and when they stopped before.</param>
    private sealed record Change(IReadOnlyList<Stroke> Added, IReadOnlyList<Stroke> Removed, IReadOnlyList<(Stroke Mark, TimeSpan? Before)> Ended, TimeSpan EndedAt, TimeSpan MadeAt);

    private readonly List<Stroke> _strokes = [];
    private readonly List<Change> _undo = [];
    private readonly List<Change> _redo = [];
    private readonly HashSet<Stroke> _faded = [];
    private readonly List<Stroke> _erasing = [];
    private readonly List<(Stroke, TimeSpan?)> _ending = [];
    private List<Stroke> _visible = [];

    /// <summary>Marks on screen, oldest first.</summary>
    public IReadOnlyList<Stroke> Strokes => replay ? _visible : _strokes;

    /// <summary>Every mark, also those at other moments of a replay.</summary>
    public IReadOnlyList<Stroke> All => _strokes;

    public bool IsReplay => replay;

    /// <summary>The replay time shown.</summary>
    public TimeSpan Time { get; private set; }

    /// <summary>The replay is playing, so its marks fade.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>Goes up with every edit, so the app knows when to save.</summary>
    public int Version { get; private set; }

    /// <summary>True while some mark is waiting to fade, so the app knows when it can go idle.</summary>
    public bool HasFadingStrokes => _strokes.Any(s => s.ClockStart is not null && s.Style.FadeAfter is not null);

    /// <summary>1 while fully visible, falling to 0. While a replay stands still its marks are fully visible.</summary>
    public double Fade(Stroke stroke, TimeSpan now) =>
        !replay ? stroke.Fade(now) : IsRunning && stroke.IsFinished ? stroke.FadeAt(Time) : 1;

    /// <summary>Returns true if other marks are visible now.</summary>
    internal bool SetTime(TimeSpan time, bool running)
    {
        bool stopped = IsRunning && !running; // half-faded marks come back to full strength
        Time = time;
        IsRunning = running;
        return ShowCurrent() || stopped;
    }

    /// <param name="onStill">Drawn on a frozen screen.</param>
    internal void Add(Stroke stroke, TimeSpan now, bool onStill = false)
    {
        if (replay)
        {
            TimeSpan latest = Time > stroke.From ? Time : stroke.From;
            stroke.Until = stroke.Style.FadeAfter is { } after ? latest + after : onStill ? latest + StillShow : null;
            if (Time < stroke.From) stroke.From = Time; // rewound while drawing
        }
        Show(stroke, now);
        Record(new Change([stroke], [], [], default, now));
    }

    /// <summary>
    /// Adds the saved marks of a replay below those already drawn. Not an undo step and not an edit. They show
    /// from the next <see cref="SetTime"/> on.
    /// </summary>
    public void Load(IEnumerable<Stroke> saved) => _strokes.InsertRange(0, saved);

    /// <summary>Removes every mark of a replay, at all moments. Cannot be undone.</summary>
    public void DeleteAll()
    {
        TakeAll();
        Version++;
    }

    /// <summary>Removes what is visible. On a replay, marks at other moments are left alone.</summary>
    public void Clear(TimeSpan now)
    {
        if (Strokes.Count == 0) return;
        foreach (Stroke s in Strokes.ToArray()) TakeAway(s);
        EndErase(now);
    }

    /// <summary>
    /// Removes the marks under the eraser at once. They become one undo step when <see cref="EndErase"/>
    /// is called, so a whole sweep comes back with one key press.
    /// </summary>
    internal bool Erase(InkPoint at, double size)
    {
        Stroke[] hit = [.. Strokes.Where(s => s.Touches(at, size))];
        foreach (Stroke s in hit) TakeAway(s);
        ShowCurrent();
        return hit.Length > 0;
    }

    internal void EndErase(TimeSpan now)
    {
        if (_erasing.Count + _ending.Count > 0) Record(new Change([], [.. _erasing], [.. _ending], Time, now));
        _erasing.Clear();
        _ending.Clear();
    }

    private void TakeAway(Stroke s)
    {
        if (replay && s.Style.FadeAfter is null && s.From < Time - EndInsteadOfRemove)
        {
            // It was there for a while, and should be again when the user goes back.
            _ending.Add((s, s.Until));
            s.Until = Time;
        }
        else
        {
            _strokes.Remove(s);
            _erasing.Add(s);
        }
    }

    /// <summary>Holds every fade clock while another surface covers this one.</summary>
    internal void Pause() => _strokes.ForEach(s => s.StopClock());

    /// <summary>Restarts the clocks from zero, so marks that were hidden are really seen again.</summary>
    internal void Resume(TimeSpan now)
    {
        if (fades) _strokes.ForEach(s => s.StartClock(now));
    }

    /// <summary>Drops marks whose time is up. Fading is not an undo step. Returns true if any went.</summary>
    public bool Expire(TimeSpan now)
    {
        return _strokes.RemoveAll(s =>
        {
            if (!s.IsGone(now)) return false;
            _faded.Add(s);
            return true;
        }) > 0;
    }

    public bool Undo(TimeSpan now) => Step(_undo, _redo, now, reverse: true);
    public bool Redo(TimeSpan now) => Step(_redo, _undo, now, reverse: false);

    /// <summary>Empties this document and hands its visible marks to another surface.</summary>
    internal IReadOnlyList<Stroke> TakeAll()
    {
        Stroke[] taken = [.. _strokes];
        _strokes.Clear();
        _undo.Clear();
        _redo.Clear();
        _faded.Clear();
        ShowCurrent();
        return taken;
    }

    private bool Step(List<Change> from, List<Change> to, TimeSpan now, bool reverse)
    {
        var passed = new HashSet<Stroke>();
        for (int i = from.Count - 1; i >= 0; i--)
        {
            Change change = from[i];
            Stroke[] all = [.. change.Added, .. change.Removed, .. change.Ended.Select(e => e.Mark)];
            if (replay)
            {
                // Only what the user can see or did just now. Other moments must not change out of sight.
                bool near = now - change.MadeAt < UndoReach || change.Ended.Any(e => Time >= (reverse ? change.EndedAt : e.Mark.From) && (e.Before is not { } end || Time < end)) ||
                    change.Added.Concat(change.Removed).Any(s => s.IsAt(Time));
                // Steps of one mark only make sense in their own order, so none may overtake another.
                if (!near || all.Any(passed.Contains))
                {
                    passed.UnionWith(all);
                    continue;
                }
            }
            from.RemoveAt(i);

            // Marks that faded by themselves are finished with, so a step that only touched those
            // would look like a key press that did nothing. Drop it and use the next one.
            Stroke[] added = [.. change.Added.Where(s => !_faded.Contains(s))], removed = [.. change.Removed.Where(s => !_faded.Contains(s))];
            if (added.Length + removed.Length + change.Ended.Count == 0) continue;

            foreach (Stroke s in reverse ? added : removed) _strokes.Remove(s);
            foreach (Stroke s in reverse ? removed : added) Show(s, now);
            // Last first: a mark can be here twice, if the replay went back while it was being erased.
            foreach ((Stroke s, TimeSpan? before) in change.Ended.Reverse()) s.Until = reverse ? before : change.EndedAt;
            to.Add(change with { MadeAt = now });
            Version++;
            ShowCurrent();
            return true;
        }
        return false;
    }

    /// <summary>Shows a mark in drawing order. The clock starts afresh, so a restored mark is really seen.</summary>
    private void Show(Stroke stroke, TimeSpan now)
    {
        if (fades) stroke.StartClock(now);
        else stroke.StopClock();
        int i = _strokes.FindIndex(s => s.Id > stroke.Id);
        _strokes.Insert(i < 0 ? _strokes.Count : i, stroke);
    }

    private bool ShowCurrent()
    {
        if (!replay) return false;
        List<Stroke> now = [.. _strokes.Where(s => s.IsAt(Time))];
        if (now.SequenceEqual(_visible)) return false;
        _visible = now;
        return true;
    }

    private void Record(Change change)
    {
        _undo.Add(change);
        _redo.Clear();
        Version++;
        ShowCurrent();
    }
}
