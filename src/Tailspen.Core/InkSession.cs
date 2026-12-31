namespace Tailspen.Core;

public enum Surface { Live, Frozen }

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
/// The only copy of the app's state. Windows and hotkeys call in; <see cref="Changed"/> tells them to
/// redraw. It knows nothing about Windows and is given the time, so every sequence can be tested.
/// </summary>
/// <remarks>Rules: the transition table in docs/design.md. Not thread-safe; use the interface thread.</remarks>
public sealed class InkSession
{
    /// <summary>A release sooner than this is a tap, unless the mouse was used meanwhile.</summary>
    public static readonly TimeSpan TapLimit = TimeSpan.FromMilliseconds(250);

    private readonly InkDocument _live = new(fades: true);
    private InkDocument _frozen = new(fades: false);
    private long _nextId;

    private TimeSpan? _keyDownAt;
    private bool _keyWasDrawing;   // drawing was already on when the key went down
    private bool _mouseUsed;       // the mouse was used while the key was down, so it is a hold
    private bool _pointerAfterStroke;

    public event Action? Changed;

    public Surface Surface { get; private set; } = Surface.Live;
    public InputMode Mode { get; private set; } = InputMode.Pointer;
    public InkStyle Style { get; set; } = new(0xFF3B30, 6, TimeSpan.FromSeconds(3));

    /// <summary>The mark under the mouse button right now.</summary>
    public Stroke? ActiveStroke { get; private set; }

    public InkDocument Document => Surface == Surface.Live ? _live : _frozen;

    /// <summary>True when the mouse belongs to tailspen. A frozen screen always draws.</summary>
    public bool IsDrawing => Surface == Surface.Frozen || Mode != InputMode.Pointer;

    public void DrawKeyDown(TimeSpan now)
    {
        if (Surface == Surface.Frozen) return;
        _keyDownAt = now;
        _keyWasDrawing = Mode != InputMode.Pointer;
        _mouseUsed = ActiveStroke is not null;
        _pointerAfterStroke = false;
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
        else GoToPointerAfterStroke();
        Changed?.Invoke();
    }

    /// <summary>Esc. On a frozen screen it goes back to live, otherwise it stops drawing.</summary>
    public void Escape(TimeSpan now)
    {
        if (Surface == Surface.Frozen)
        {
            Unfreeze(now);
            return;
        }
        _keyDownAt = null;
        GoToPointerAfterStroke();
        Changed?.Invoke();
    }

    /// <summary>Freezes. Live marks move across, stop fading and can still be undone.</summary>
    public void Freeze(TimeSpan now)
    {
        if (Surface == Surface.Frozen) return;
        ResetInput(now);
        _live.Expire(now);
        _frozen = new InkDocument(fades: false);
        foreach (Stroke s in _live.TakeAll()) _frozen.Add(s, now);
        Surface = Surface.Frozen;
        Changed?.Invoke();
    }

    /// <summary>Back to the live screen, in pointer mode. Marks on the frozen screen are discarded.</summary>
    public void Unfreeze(TimeSpan now)
    {
        if (Surface == Surface.Live) return;
        ResetInput(now);
        _frozen = new InkDocument(fades: false);
        Surface = Surface.Live;
        Changed?.Invoke();
    }

    /// <summary>Monitors changed, the PC locked, or it slept: return to the one state that is always safe.</summary>
    public void EnvironmentChanged(TimeSpan now)
    {
        if (Surface == Surface.Frozen) Unfreeze(now);
        ResetInput(now);
        Changed?.Invoke();
    }

    public void BeginStroke(InkPoint at, TimeSpan now)
    {
        if (!IsDrawing || ActiveStroke is not null) return;
        _mouseUsed = true;
        ActiveStroke = new Stroke(_nextId++, Style, at, now);
        Changed?.Invoke();
    }

    /// <summary>Adds a mouse position. Does not raise <see cref="Changed"/>: it happens hundreds of times a second.</summary>
    public void ExtendStroke(InkPoint at, TimeSpan now) => ActiveStroke?.Extend(at, now);

    public void EndStroke(TimeSpan now)
    {
        if (ActiveStroke is null) return;
        CommitActiveStroke(now);
        if (_pointerAfterStroke) SetPointer();
        Changed?.Invoke();
    }

    public void Undo(TimeSpan now) { if (ActiveStroke is null && Document.Undo(now)) Changed?.Invoke(); }
    public void Redo(TimeSpan now) { if (ActiveStroke is null && Document.Redo(now)) Changed?.Invoke(); }

    public void Clear(TimeSpan now)
    {
        if (ActiveStroke is not null) return;
        Document.Clear();
        Changed?.Invoke();
    }

    /// <summary>Removes marks whose time is up.</summary>
    public void Tick(TimeSpan now) { if (Document.Expire(now)) Changed?.Invoke(); }

    /// <summary>
    /// Leaves drawing, but not in the middle of a mark. Letting the app underneath receive the mouse
    /// while the button is still down would give it a release without a press.
    /// </summary>
    private void GoToPointerAfterStroke()
    {
        if (ActiveStroke is null) SetPointer();
        else _pointerAfterStroke = true;
    }

    private void SetPointer()
    {
        Mode = InputMode.Pointer;
        _pointerAfterStroke = false;
    }

    private void ResetInput(TimeSpan now)
    {
        if (ActiveStroke is not null) CommitActiveStroke(now);
        _keyDownAt = null;
        SetPointer();
    }

    private void CommitActiveStroke(TimeSpan now)
    {
        Stroke s = ActiveStroke!;
        ActiveStroke = null;
        s.Finish();
        Document.Add(s, now);
    }
}
