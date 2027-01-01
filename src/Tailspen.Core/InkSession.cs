namespace Tailspen.Core;

public enum Surface { Live, Frozen, Board }

public enum BoardColor { White, Black }

public enum InputMode
{
    /// <summary>Clicks go to the app underneath.</summary>
    Pointer,
    /// <summary>Drawing for as long as the draw key is down.</summary>
    Held,
    /// <summary>Drawing until switched off.</summary>
    Latched,
}

/// <summary>
/// The only copy of the drawing state. Windows and hotkeys call in; <see cref="Changed"/> tells them to
/// redraw. It knows nothing about Windows and is given the time, so every sequence can be tested.
/// </summary>
/// <remarks>Rules: the transition table in docs/design.md. Not thread-safe; use the interface thread.</remarks>
public sealed class InkSession
{
    /// <summary>A release sooner than this is a tap, unless the mouse was used meanwhile.</summary>
    public static readonly TimeSpan TapLimit = TimeSpan.FromMilliseconds(250);

    private Dictionary<BoardColor, InkDocument> _boards = new()
    {
        [BoardColor.White] = new(fades: false),
        [BoardColor.Black] = new(fades: false),
    };
    private long _nextId;

    private TimeSpan? _keyDownAt;
    private bool _keyWasDrawing;   // drawing was already on when the key went down
    private bool _mouseUsed;       // the mouse was used while the key was down, so it is a hold
    private bool _leaveWhenIdle;   // go to pointer, or off a frozen screen or board, once the mark is finished
    private bool _frozenUnderBoard;
    private TimeSpan _typingFrom;  // the replay time at which the text was begun
    private InkDocument _frozenInk = new(fades: false);
    private double _eraserSize;
    private readonly InkDocument _ordinaryInk = new(fades: true);

    public InkSession() => LiveInk = _ordinaryInk;

    public event Action? Changed;

    public Surface Surface { get; private set; } = Surface.Live;
    public BoardColor Board { get; private set; }
    public InputMode Mode { get; private set; } = InputMode.Pointer;

    /// <summary>What the next mark will look like. The tool in it decides what a press of the mouse does.</summary>
    public InkStyle Style { get; set; } = new(Tool.Pen, 0xFF3B30, 6, TimeSpan.FromSeconds(3));

    /// <summary>The mark under the mouse button right now.</summary>
    public Stroke? ActiveStroke { get; private set; }

    /// <summary>The eraser is under the mouse button right now.</summary>
    public bool IsErasing { get; private set; }

    /// <summary>Where text is being typed, or null.</summary>
    public InkPoint? TypingAt { get; private set; }

    /// <summary>What the live screen shows: ordinary fading ink, or the marks of the open replay.</summary>
    public InkDocument LiveInk { get; private set; }

    /// <summary>A replay's marks belong to the moment that is frozen, so they need no document of their own.</summary>
    public InkDocument FrozenInk => LiveInk.IsReplay && !IsRecalled ? LiveInk : _frozenInk;

    /// <summary>The ink of the last frozen screen that was left with marks on it, or null. Never a replay's: those are kept with their moment.</summary>
    public InkDocument? LastFrozen { get; private set; }

    /// <summary>The frozen screen is <see cref="LastFrozen"/>, brought back. Live ink waits beneath it, as it does beneath a board.</summary>
    public bool IsRecalled { get; private set; }

    public InkDocument BoardInk => _boards[Board];
    public InkDocument Document => Surface switch { Surface.Live => LiveInk, Surface.Frozen => FrozenInk, _ => BoardInk };

    /// <summary>A frozen screen exists, whether or not a board covers it.</summary>
    public bool HasFrozenScreen => Surface == Surface.Frozen || Surface == Surface.Board && _frozenUnderBoard;

    /// <summary>True when the mouse belongs to tailspen. A frozen screen or board always draws.</summary>
    public bool IsDrawing => Surface != Surface.Live || Mode != InputMode.Pointer;

    private bool IsBusy => ActiveStroke is not null || IsErasing || TypingAt is not null;

    // --- Input mode

    public void DrawKeyDown(TimeSpan now)
    {
        if (Surface != Surface.Live) return;
        _keyDownAt = now;
        _keyWasDrawing = Mode != InputMode.Pointer;
        _mouseUsed = IsBusy;
        _leaveWhenIdle = false;
        if (!_keyWasDrawing) Mode = InputMode.Held;
        Changed?.Invoke();
    }

    public void DrawKeyUp(TimeSpan now)
    {
        // Null if the press was cancelled by freezing, Esc or a monitor change.
        if (_keyDownAt is not { } downAt) return;
        _keyDownAt = null;

        bool tap = !_mouseUsed && now - downAt < TapLimit;
        if (tap && !_keyWasDrawing) Mode = InputMode.Latched;
        else LeaveWhenIdle(now);
        Changed?.Invoke();
    }

    /// <summary>The mouse wheel turned. Counts as using the mouse, so releasing the draw key ends a hold.</summary>
    public void MouseUsed() => _mouseUsed = true;

    /// <summary>Turns drawing on or off from the toolbar.</summary>
    public void SetDrawing(bool on, TimeSpan now)
    {
        if (on && Surface == Surface.Live)
        {
            _leaveWhenIdle = false;
            Mode = InputMode.Latched;
        }
        else if (!on)
        {
            _keyDownAt = null;
            LeaveWhenIdle(now);
        }
        Changed?.Invoke();
    }

    /// <summary>Esc. Leaves a board or frozen screen, otherwise stops drawing.</summary>
    public void Escape(TimeSpan now) => SetDrawing(false, now);

    // --- Surfaces

    /// <summary>Freezes. Live marks move across, stop fading and can still be undone.</summary>
    public void Freeze(TimeSpan now)
    {
        if (Surface != Surface.Live) return;
        ResetInput(now);
        if (!LiveInk.IsReplay)
        {
            LiveInk.Expire(now);
            _frozenInk = new InkDocument(fades: false);
            foreach (Stroke s in LiveInk.TakeAll()) _frozenInk.Add(s, now);
        }
        Surface = Surface.Frozen;
        if (LiveInk.IsReplay) LiveInk.SetTime(LiveInk.Time, running: false);
        Changed?.Invoke();
    }

    /// <summary>The marks of a board, whether it is open or not.</summary>
    public InkDocument InkOn(BoardColor color) => _boards[color];

    /// <summary>At the start: what was kept from the last time. Undo does not reach it.</summary>
    public void Restore(IReadOnlyList<Stroke> frozen, IReadOnlyList<Stroke> white, IReadOnlyList<Stroke> black)
    {
        if (frozen.Count > 0)
        {
            LastFrozen = new InkDocument(fades: false);
            LastFrozen.Load(frozen);
        }
        _boards[BoardColor.White].Load(white);
        _boards[BoardColor.Black].Load(black);
    }

    /// <summary>
    /// Lets something else, such as a check, use the session: the boards are empty and there is no last frozen drawing.
    /// Call the result on the live screen to put the user's back.
    /// </summary>
    public Action Lend()
    {
        (InkDocument? last, Dictionary<BoardColor, InkDocument> boards) = (LastFrozen, _boards);
        LastFrozen = null;
        _boards = boards.Keys.ToDictionary(c => c, _ => new InkDocument(fades: false));
        return () => (LastFrozen, _boards) = (last, boards);
    }

    /// <summary>Brings the last frozen screen back, with its undo steps.</summary>
    /// <returns>False if there is none, or the live screen is not in view.</returns>
    public bool Recall(TimeSpan now)
    {
        if (Surface != Surface.Live || LastFrozen is not { } last) return false;
        ResetInput(now);
        LiveInk.Expire(now);
        LiveInk.Pause();
        _frozenInk = last;
        IsRecalled = true;
        Surface = Surface.Frozen;
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Opens a board, switches to the other color, or closes it if it is already open. Each board keeps
    /// its own marks until they are cleared.
    /// </summary>
    public void ToggleBoard(BoardColor color, TimeSpan now)
    {
        if (Surface == Surface.Board && Board == color)
        {
            SetDrawing(false, now);
            return;
        }
        ResetInput(now);
        if (Surface != Surface.Board)
        {
            _frozenUnderBoard = Surface == Surface.Frozen;
            LiveInk.Expire(now);
            LiveInk.Pause();
        }
        Surface = Surface.Board;
        Board = color;
        Changed?.Invoke();
    }

    /// <summary>Monitors changed, the PC locked, or it slept: return to the one state that is always safe.</summary>
    public void EnvironmentChanged(TimeSpan now)
    {
        ResetInput(now);
        Changed?.Invoke(); // a mark cut short still belongs to the screen being left
        while (Surface != Surface.Live) LeaveSurface(now);
        Changed?.Invoke();
    }

    // --- Replay

    /// <summary>
    /// Shows the marks of a replay on the live screen, or ordinary ink again. Ordinary marks keep fading meanwhile,
    /// so old ones do not pop up when the replay closes.
    /// </summary>
    /// <param name="replay">A document made for a replay, or null.</param>
    /// <returns>False if it has to wait for a mark, a frozen screen or a board. Ask again later.</returns>
    public bool UseReplay(InkDocument? replay, TimeSpan now)
    {
        InkDocument wanted = replay ?? _ordinaryInk;
        if (wanted == LiveInk) return true;
        if (Surface != Surface.Live || IsBusy) return false;
        LiveInk = wanted;
        LiveInk.Expire(now);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Moves the marks to this replay time. A frozen screen holds its moment.</summary>
    /// <param name="running">False while paused. Marks are then fully visible.</param>
    public void SetReplayTime(TimeSpan time, bool running)
    {
        if (LiveInk.IsReplay && !HasFrozenScreen && LiveInk.SetTime(time, running)) Changed?.Invoke();
    }

    // --- Marks

    /// <param name="at">Where the mouse button went down.</param>
    /// <param name="ground">The camera of the picture there, for zones. A board never has a ground.</param>
    /// <param name="eraser">Erase with this size, whatever the tool is.</param>
    public void PointerDown(InkPoint at, TimeSpan now, GroundView? ground = null, double? eraser = null)
    {
        if (!IsDrawing || IsBusy) return;
        _mouseUsed = true;
        switch (eraser is null ? Style.Tool : Tool.Eraser)
        {
            case Tool.Eraser:
                IsErasing = true;
                _eraserSize = eraser ?? Style.Size;
                Document.Erase(at, _eraserSize);
                break;
            case Tool.Text:
                TypingAt = at;
                _typingFrom = Document.Time;
                break;
            case Tool.Step:
                int next = Document.Strokes.Select(s => s.Number).DefaultIfEmpty().Max() + 1;
                ActiveStroke = new Stroke(_nextId++, Style, at, now) { Number = next, From = Document.Time };
                break;
            default:
                ActiveStroke = new Stroke(_nextId++, Style, at, now)
                {
                    From = Document.Time,
                    Ground = !Style.Tool.IsOnGround() ? null : Surface == Surface.Board ? GroundView.Flat : ground ?? GroundView.Flat,
                };
                break;
        }
        Changed?.Invoke();
    }

    /// <summary>Raises <see cref="Changed"/> only if marks were erased, because it runs hundreds of times a second.</summary>
    public void PointerMove(InkPoint at, TimeSpan now, bool straight = false)
    {
        if (IsErasing)
        {
            if (Document.Erase(at, _eraserSize)) Changed?.Invoke();
        }
        else ActiveStroke?.Extend(at, now, straight);
    }

    public void PointerUp(TimeSpan now)
    {
        if (ActiveStroke is null && !IsErasing) return;
        FinishMark(now);
        FinishLeaving(now);
    }

    /// <param name="end">Bottom right of the text as measured on screen, so the eraser can find it.</param>
    public void FinishTyping(string text, InkPoint end, TimeSpan now)
    {
        if (TypingAt is not { } at) return;
        TypingAt = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            var stroke = new Stroke(_nextId++, Style with { Tool = Tool.Text }, at, now) { Text = text, From = _typingFrom };
            stroke.Finish(end);
            Document.Add(stroke, now, onStill: Surface == Surface.Frozen);
        }
        FinishLeaving(now);
    }

    /// <returns>False if there was nothing to undo.</returns>
    public bool Undo(TimeSpan now)
    {
        if (IsBusy || !Document.Undo(now)) return false;
        Changed?.Invoke();
        return true;
    }

    public void Redo(TimeSpan now) { if (!IsBusy && Document.Redo(now)) Changed?.Invoke(); }

    public void Clear(TimeSpan now)
    {
        if (IsBusy) return;
        Document.Clear(now);
        Changed?.Invoke();
    }

    /// <summary>Removes marks whose time is up.</summary>
    public void Tick(TimeSpan now) { if (LiveInk.Expire(now)) Changed?.Invoke(); }

    // --- Shared steps

    /// <summary>
    /// Leaves, but not in the middle of a mark. Letting the app underneath receive the mouse while the
    /// button is still down would give it a release without a press.
    /// </summary>
    private void LeaveWhenIdle(TimeSpan now)
    {
        _leaveWhenIdle = true;
        if (!IsBusy) LeaveIfAsked(now);
    }

    /// <summary>Reports the finished mark before leaving, so a frozen screen is complete when it is saved.</summary>
    private void FinishLeaving(TimeSpan now)
    {
        Changed?.Invoke();
        if (!_leaveWhenIdle) return;
        LeaveIfAsked(now);
        Changed?.Invoke();
    }

    private void LeaveIfAsked(TimeSpan now)
    {
        if (!_leaveWhenIdle) return;
        _leaveWhenIdle = false;
        if (Surface == Surface.Live) Mode = InputMode.Pointer;
        else LeaveSurface(now);
    }

    /// <summary>Goes one surface down: board to what it covered, frozen to live. Always arrives in pointer mode.</summary>
    private void LeaveSurface(TimeSpan now)
    {
        if (Surface == Surface.Board && _frozenUnderBoard)
        {
            Surface = Surface.Frozen;
        }
        else
        {
            if (Surface == Surface.Board || IsRecalled) LiveInk.Resume(now);
            if (Surface == Surface.Frozen)
            {
                if (_frozenInk.Strokes.Count > 0) LastFrozen = _frozenInk;
                else if (IsRecalled) LastFrozen = null; // the user cleared it
                IsRecalled = false;
                _frozenInk = new InkDocument(fades: false);
            }
            Surface = Surface.Live;
        }
        _frozenUnderBoard = false;
        Mode = InputMode.Pointer;
    }

    private void ResetInput(TimeSpan now)
    {
        FinishMark(now);
        TypingAt = null;
        _keyDownAt = null;
        _leaveWhenIdle = false;
        Mode = InputMode.Pointer;
    }

    private void FinishMark(TimeSpan now)
    {
        if (IsErasing)
        {
            IsErasing = false;
            Document.EndErase(now);
        }
        if (ActiveStroke is { } s)
        {
            ActiveStroke = null;
            s.Finish();
            Document.Add(s, now, onStill: Surface == Surface.Frozen);
        }
    }
}
