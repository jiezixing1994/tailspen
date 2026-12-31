namespace Tailspen.Core;

/// <summary>The marks on one surface, with undo and redo.</summary>
/// <param name="fades">True for the live screen. False where marks stay until the user leaves.</param>
public sealed class InkDocument(bool fades)
{
    private abstract record Change(IReadOnlyList<Stroke> Strokes);
    private sealed record Added(Stroke Stroke) : Change([Stroke]);
    private sealed record Removed(IReadOnlyList<Stroke> Strokes) : Change(Strokes);

    private readonly List<Stroke> _strokes = [];
    private readonly Stack<Change> _undo = new();
    private readonly Stack<Change> _redo = new();
    private readonly HashSet<Stroke> _faded = [];

    /// <summary>Marks on screen, oldest first.</summary>
    public IReadOnlyList<Stroke> Strokes => _strokes;

    /// <summary>True while some mark is waiting to fade, so the app knows when it can go idle.</summary>
    public bool HasFadingStrokes => _strokes.Any(s => s.ClockStart is not null && s.Style.FadeAfter is not null);

    internal void Add(Stroke stroke, TimeSpan now)
    {
        Show(stroke, now);
        Record(new Added(stroke));
    }

    public void Clear()
    {
        if (_strokes.Count == 0) return;
        Record(new Removed([.. _strokes]));
        _strokes.Clear();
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
        return taken;
    }

    private bool Step(Stack<Change> from, Stack<Change> to, TimeSpan now, bool reverse)
    {
        while (from.TryPop(out Change? change))
        {
            // Marks that faded by themselves are finished with, so a step that only touched those
            // would look like a key press that did nothing. Drop it and use the next one.
            Stroke[] strokes = [.. change.Strokes.Where(s => !_faded.Contains(s))];
            if (strokes.Length == 0) continue;

            bool show = change is Added ? !reverse : reverse;
            foreach (Stroke s in strokes)
            {
                if (show) Show(s, now);
                else _strokes.Remove(s);
            }
            to.Push(change);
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

    private void Record(Change change)
    {
        _undo.Push(change);
        _redo.Clear();
    }
}
