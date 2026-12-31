using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// Connects the session to Windows: input goes in, and <see cref="Sync"/> makes the windows, hotkeys and
/// timer match whatever state comes out.
/// </summary>
internal sealed class Controller : IDisposable
{
    public static readonly KeyChoice DrawKey = new(0x29), FreezeKey = new(0x29, Ctrl: true);
    private static readonly KeyChoice EscapeKey = new(0x01), UndoKey = new(0x2C), RedoKey = new(0x2D), ClearKey = new(0x2E);

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Hotkeys _hotkeys = new();
    private readonly MediaPauser _media = new();
    private readonly List<int> _drawingKeys = [];
    private readonly DispatcherTimer _fade = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly bool _canUnfreezeByKey;

    private List<ScreenWindow> _live = [];
    private List<ScreenWindow> _frozen = [];
    private bool _frozenVisible;
    private bool _capturing;

    /// <summary>A problem the user should know about.</summary>
    public event Action<string>? Problem;

    public Controller()
    {
        Session.Changed += Sync;
        _fade.Tick += (_, _) =>
        {
            Session.Tick(Now);
            foreach (ScreenWindow w in _live) w.Ink.UpdateFading(Now);
        };

        OpenLiveWindows();
        if (_hotkeys.AddHold(DrawKey, () => Session.DrawKeyDown(Now), () => Session.DrawKeyUp(Now)) is null)
            ConflictingKeys.Add(DrawKey);
        _canUnfreezeByKey = _hotkeys.Add(FreezeKey, ToggleFreeze) is not null;
        if (!_canUnfreezeByKey) ConflictingKeys.Add(FreezeKey);

        // Letters are only taken while drawing, but a conflict should be known now, not mid-lesson.
        foreach (KeyChoice key in new[] { EscapeKey, UndoKey, RedoKey, ClearKey })
        {
            if (_hotkeys.Add(key, () => { }) is { } id) _hotkeys.Remove(id);
            else ConflictingKeys.Add(key);
        }

        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerChanged;
        Sync();
    }

    public InkSession Session { get; } = new();
    public List<KeyChoice> ConflictingKeys { get; } = [];
    public TimeSpan Now => _clock.Elapsed;

    public async void ToggleFreeze()
    {
        if (_capturing) return;
        if (Session.Surface == Surface.Frozen) Session.Unfreeze(Now);
        else await FreezeAsync();
    }

    private async Task FreezeAsync()
    {
        if (!_canUnfreezeByKey && ConflictingKeys.Contains(EscapeKey))
        {
            Problem?.Invoke("Freezing is off, because other apps own both keys that would unfreeze the screen.");
            return;
        }

        _capturing = true;
        try
        {
            List<ScreenWindow> windows = [];
            // Take our own ink off the screen, or it would be baked into the picture. Windows needs to
            // compose a frame without it before the copy: the first flush may end a frame already begun.
            foreach (ScreenWindow w in _live) w.SetCloaked(true);
            try
            {
                Native.DwmFlush();
                Native.DwmFlush();
                foreach (Int32Rect monitor in Screens.All())
                    windows.Add(Listen(new ScreenWindow(monitor, Screens.Capture(monitor))));
            }
            finally
            {
                foreach (ScreenWindow w in _live) w.SetCloaked(false);
            }

            _frozen = windows;
            foreach (ScreenWindow w in windows) w.ShowCloaked(true);
            Session.Freeze(Now);
            _media.Pause();
            await FramesAsync(2);

            if (_frozen != windows || Session.Surface != Surface.Frozen) return; // Esc came first
            foreach (ScreenWindow w in windows) w.SetCloaked(false);
            _frozenVisible = true;
            Sync();
        }
        catch (Exception e)
        {
            Log.Write("Freeze failed: " + e);
            Session.EnvironmentChanged(Now);
            Problem?.Invoke("The screen could not be frozen. Drawing on the live screen still works.");
        }
        finally
        {
            _capturing = false;
        }
    }

    /// <summary>Makes everything on screen match the session. Safe to call at any time.</summary>
    private void Sync()
    {
        bool live = Session.Surface == Surface.Live;
        if (live && _frozen.Count > 0)
        {
            foreach (ScreenWindow w in _frozen) w.Close();
            _frozen = [];
            _frozenVisible = false;
            _media.Resume();
        }

        // Until the still is on screen the live windows keep the mouse, so no click slips through to the app.
        bool liveInUse = !_frozenVisible;
        foreach (ScreenWindow w in _live)
        {
            w.SetDrawing(Session.IsDrawing && liveInUse);
            if (liveInUse) w.Ink.Sync(Session.Document.Strokes, Session.ActiveStroke);
            else w.Ink.Sync([], null);
            w.Ink.UpdateFading(Now);
        }
        foreach (ScreenWindow w in _frozen) w.Ink.Sync(Session.Document.Strokes, Session.ActiveStroke);

        SetDrawingKeys(Session.IsDrawing);
        _fade.IsEnabled = live && Session.Document.HasFadingStrokes;
    }

    private void SetDrawingKeys(bool on)
    {
        if (on == _drawingKeys.Count > 0) return;
        if (!on)
        {
            _drawingKeys.ForEach(_hotkeys.Remove);
            _drawingKeys.Clear();
            return;
        }
        Take(EscapeKey, () => Session.Escape(Now));
        Take(UndoKey, () => Session.Undo(Now));
        Take(RedoKey, () => Session.Redo(Now));
        Take(ClearKey, () => Session.Clear(Now));

        void Take(KeyChoice key, Action action)
        {
            if (_hotkeys.Add(key, action) is { } id) _drawingKeys.Add(id);
        }
    }

    private void OpenLiveWindows()
    {
        foreach (ScreenWindow w in _live) w.Close();
        _live = [.. Screens.All().Select(m => Listen(new ScreenWindow(m, null)))];
        foreach (ScreenWindow w in _live) w.ShowCloaked(false);
    }

    private ScreenWindow Listen(ScreenWindow w)
    {
        w.Pressed += p => Session.BeginStroke(p, Now);
        w.Moved += p =>
        {
            if (Session.ActiveStroke is not { } stroke) return;
            Session.ExtendStroke(p, Now);
            // Every monitor, because a mark can cross from one to the next.
            foreach (ScreenWindow each in _frozenVisible ? _frozen : _live) each.Ink.UpdateStroke(stroke);
        };
        w.Released += p =>
        {
            Session.ExtendStroke(p, Now);
            Session.EndStroke(Now);
        };
        w.Interrupted += () => Session.EndStroke(Now);
        return w;
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => ResetScreens();
    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e) => ResetScreens();
    private void OnPowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange) ResetScreens(); // StatusChange is only the battery
    }

    private void ResetScreens() => _dispatcher.BeginInvoke(() =>
    {
        Session.EnvironmentChanged(Now);
        OpenLiveWindows();
        Sync();
    });

    private static async Task FramesAsync(int count)
    {
        for (int i = 0; i < count; i++)
        {
            var frame = new TaskCompletionSource();
            void OnFrame(object? s, EventArgs e) => frame.TrySetResult();
            CompositionTarget.Rendering += OnFrame;
            await frame.Task;
            CompositionTarget.Rendering -= OnFrame;
        }
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerChanged;
        _fade.Stop();
        _hotkeys.Dispose();
        foreach (ScreenWindow w in _live.Concat(_frozen)) w.Close();
    }
}
