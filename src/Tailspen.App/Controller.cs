using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Tailspen.App.Recording;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// Connects the session to Windows: input goes in, and <see cref="Sync"/> makes the windows, hotkeys and
/// timer match whatever state comes out. Nothing here remembers drawing state of its own.
/// </summary>
internal sealed partial class Controller : IDisposable
{
    /// <summary>One frame at 60 Hz, rounded up.</summary>
    private const int FrameMs = 17;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Hotkeys _hotkeys = new();
    private readonly MediaPauser _media = new();
    private readonly DispatcherTimer _replayTick = new(DispatcherPriority.Render);
    private readonly Hint _hint = new();
    private readonly Halo _halo = new();
    private readonly DispatcherTimer _fade = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _boardWatch = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly SettingsFile _file;
    private readonly List<Task<bool>> _recaps = [];

    private List<ScreenWindow> _live = [];
    private List<ScreenWindow> _frozen = [];
    private List<ScreenWindow> _board = [];
    private BoardColor? _boardShown;
    private Still? _still;
    private InkDocument? _frozenInk; // what the frozen windows show
    private bool _wasLatched;
    private TextEditor? _editor;
    private RegionPicker? _picker;
    private bool _drawingKeysOn;
    private bool _replayKeysOn;
    private bool _replayInkShows;
    private bool _keysSuspended;
    private bool _temporarySettings;
    private bool _drawingLive;
    private bool _shooting; // a screenshot is about to be taken
    private int _leaveRequests; // Esc, lock and the like, so a freeze under way can tell it was called off

    /// <summary>The pictures that belong to the last frozen drawing, so it can be brought back.</summary>
    /// <param name="Kept">The same pictures as files.</param>
    /// <param name="Screens">Null after a restart, until they are wanted.</param>
    /// <param name="Saved">The version of its ink that the recap has, or -1 if it has none.</param>
    private sealed record Still(InkDocument Ink, IReadOnlyList<KeptScreen> Kept, List<(Int32Rect Monitor, BitmapSource Picture)>? Screens, int Saved);

    /// <summary>A problem the user should know about.</summary>
    public event Action<string>? Problem;

    /// <summary>The tool, color, mode or a setting changed.</summary>
    public event Action? Refreshed;

    public Controller(SettingsFile file, Settings settings, bool temporarySettings = false)
    {
        _temporarySettings = temporarySettings;
        _file = file;
        Tools = new ToolBox(settings);
        Tools.Changed += OnToolsChanged;
        Session.Style = Tools.Style;
        if (!temporarySettings) LoadKept(settings);
        _keep.Tick += (_, _) => KeepNow();
        Session.Changed += Sync;
        _fade.Tick += (_, _) =>
        {
            Session.Tick(Now);
            foreach (ScreenWindow w in _live) w.Ink.UpdateFading(Session.LiveInk, Now);
        };
        _save.Tick += (_, _) => SaveNow();
        _boardWatch.Tick += (_, _) => SetDrawingKeys(WantDrawingKeys);

        Replay = new ReplayLink(Session, () => Settings, Tell);
        Replay.Changed += () =>
        {
            SetReplayKeys(WantReplayKeys);
            Refreshed?.Invoke();
        };
        Replay.Problem += text => Problem?.Invoke(text);
        _replayTick.Tick += (_, _) => FollowReplay();
        Lessons = new RecorderCard(this);
        Keys = new KeysCard(this);

        OpenLiveWindows();
        RegisterKeys();
        ApplySettings();

        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerChanged;
        Sync();
    }

    public InkSession Session { get; } = new();
    public ReplayLink Replay { get; }
    public RecorderCard Lessons { get; }
    public KeysCard Keys { get; }
    public ToolBox Tools { get; private set; }
    public Settings Settings => Tools.Settings;
    public List<Command> ConflictingKeys { get; } = [];
    public TimeSpan Now => _clock.Elapsed;

    /// <summary>The still is on screen, not just being made.</summary>
    public bool FrozenVisible { get; private set; }
    public bool IsCapturing { get; private set; }

    /// <summary>Monitors may have changed. Everything that has a place on them should check it.</summary>
    public event Action? ScreensReset;

    /// <summary>True while a check runs on settings that are not the user's.</summary>
    public bool HasTemporarySettings => _temporarySettings;

    /// <summary>Set by the toolbar, so it can stay above windows that open later.</summary>
    public Action RaiseToolbar { get; set; } = () => { };

    /// <summary>Set by the toolbar: the mouse is on it, where the change can be seen and a note would only cover it.</summary>
    public Func<bool> MouseIsOnToolbar { get; set; } = () => false;

    /// <summary>Set by the toolbar: closes its options. False if they were not open.</summary>
    public Func<bool> CloseOptions { get; set; } = () => false;

    public string NameOfKey(Command command) => Settings.Keys[command].Name();

    // --- Commands

    public async void Run(Command command)
    {
        switch (command) // also while the screenshot picker is open: nothing may keep a recording from stopping
        {
            case Command.Record: Lessons.Press(); return;
            case Command.PauseRecording: Lessons.PauseOrResume(); return;
        }
        if (_picker is not null)
        {
            if (command == Command.Leave) _picker.Cancel();
            return;
        }
        switch (command)
        {
            case Command.Freeze: await ToggleFreezeAsync(); break;
            case Command.LastFrozen: await RecallAsync(); break;
            case Command.Help: Keys.Toggle(); break;
            case Command.GhostMode:
                Settings.GhostMode = !Settings.GhostMode;
                ApplySettings();
                Tell(Settings.GhostMode ? "Ghost Mode: toolbar hidden" : "Toolbar shown");
                break;
            case Command.Leave: OnEscape(); break;
            case Command.Pen: Tools.Select(Tool.Pen); break;
            case Command.Highlighter: Tools.Select(Tool.Highlighter); break;
            case Command.Area: Tools.Select(Tool.Area); break;
            case Command.Arrow: Tools.Select(Tool.Arrow); break;
            case Command.Line: Tools.Select(Tool.Line); break;
            case Command.Box: Tools.Select(Tool.Box); break;
            case Command.Ellipse: Tools.Select(Tool.Ellipse); break;
            case Command.GroundCircle: Tools.Select(Tool.GroundCircle); break;
            case Command.GroundPath: Tools.Select(Tool.GroundPath); break;
            case Command.Text: Tools.Select(Tool.Text); break;
            case Command.Step: Tools.Select(Tool.Step); break;
            case Command.Eraser: Tools.Select(Tool.Eraser); break;
            case Command.Undo: Undo(); break;
            case Command.Redo: Session.Redo(Now); break;
            case Command.Clear: Session.Clear(Now); break;
            case Command.PreviousColor: Tools.StepColor(-1); break;
            case Command.NextColor: Tools.StepColor(1); break;
            case Command.FadeOnOff: Tools.SetFade(!Settings.Fade); break;
            case Command.FadeTime: Tools.ToggleFadeTime(Now); break;
            case >= Command.Preset1 and <= Command.Preset5: Tools.UsePreset(command - Command.Preset1); break;
            case Command.Whiteboard: ToggleBoard(BoardColor.White); break;
            case Command.Blackboard: ToggleBoard(BoardColor.Black); break;
            case Command.Screenshot: TakeScreenshot(); break;
            case Command.Halo:
                Settings.Halo = !Settings.Halo;
                ApplySettings();
                break;
            case Command.PreviousDrawing: GoToDrawing(-1); break;
            case Command.NextDrawing: GoToDrawing(1); break;
            case Command.KeepWithReplay:
                Settings.KeepWithReplay = !Settings.KeepWithReplay;
                ApplySettings();
                Tell(Settings.KeepWithReplay ? "Drawings stay with the replay" : "Ordinary drawings");
                break;
        }
    }

    public void Undo()
    {
        int before = Session.Document.Strokes.Count;
        // On a replay undo also reaches a mark that has just gone out of sight. Say so, or it looks like nothing happened.
        if (Session.Undo(Now) && Session.Document.IsReplay && Session.Document.Strokes.Count == before) Tell("Undone");
    }

    private void GoToDrawing(int direction)
    {
        if (!Replay.IsConnected || IsCapturing || Session.Surface == Surface.Board || Session.ActiveStroke is not null || Session.IsErasing) return;
        _editor?.Finish(keep: true);
        if (!Settings.KeepWithReplay)
        {
            Settings.KeepWithReplay = true; // or there would be nothing to see
            ApplySettings();
        }
        if (Replay.GoToDrawing(direction) && Session.HasFrozenScreen)
        {
            Replay.ForgetPause(); // it stays paused at the drawing
            Session.Escape(Now);
        }
    }

    /// <summary>Takes hold of the drawings in view now. Call the result once the user has confirmed.</summary>
    public Action? DeleteReplayDrawings() => Replay.DeleteDrawings() is not { } delete ? null : () =>
    {
        delete();
        Sync();
    };

    private void FollowReplay()
    {
        Replay.Tick(Now);
        _replayTick.Interval = TimeSpan.FromMilliseconds(Replay.IsConnected ? 33 : 250);
        if (Replay.IsConnected && Session.LiveInk.IsReplay)
            foreach (ScreenWindow w in _live) w.Ink.UpdateFading(Session.LiveInk, Now);

        // Not over the screenshot picker or the text box. It happens when they are gone.
        bool shows = _picker is null && _editor is null && Session.Surface == Surface.Live && Session.LiveInk.IsReplay && Session.LiveInk.Strokes.Count > 0;
        if (shows && !_replayInkShows) RaiseLive();
        _replayInkShows = shows;
    }

    /// <summary>A window opened later could otherwise cover the ink. Only for the live screen, or the sheet would end up above a still.</summary>
    private void RaiseLive()
    {
        foreach (ScreenWindow w in _live) w.Raise();
        RaiseFloating();
    }

    /// <summary>Esc and the toolbar's cursor button: one step back toward the live screen.</summary>
    public void StopDrawing()
    {
        _leaveRequests++;
        _editor?.Finish(keep: true);
        bool wasLive = Session.Surface == Surface.Live && Session.IsDrawing;
        Session.Escape(Now);
        if (wasLive && !Session.IsDrawing) Tell("Drawing off");
    }

    /// <summary>Esc first closes what lies over the drawing, so that one press too many does not end a frozen screen.</summary>
    private void OnEscape()
    {
        if (Keys.IsVisible) Keys.Hide();
        else if (!CloseOptions()) StopDrawing();
    }

    /// <summary>All the way back, for windows such as Settings that a frozen screen or board would cover.</summary>
    public void BackToLive()
    {
        _leaveRequests++;
        _editor?.Finish(keep: true);
        Session.EnvironmentChanged(Now);
    }

    private void ToggleBoard(BoardColor color)
    {
        _editor?.Finish(keep: true); // the text belongs to the screen it was typed on
        Session.ToggleBoard(color, Now);
        if (Session.Surface == Surface.Board) Tell($"{(color == BoardColor.White ? "Whiteboard" : "Blackboard")}. {NameOfKey(Command.Leave)} goes back");
    }

    /// <summary>A tool picked on the toolbar: also turns drawing on, because that is what the click was for.</summary>
    public void Use(Tool tool)
    {
        Tools.Select(tool);
        if (!Session.IsDrawing) Session.SetDrawing(true, Now);
    }

    private void OnToolsChanged(string what)
    {
        _editor?.Finish(keep: true);
        Session.Style = Tools.Style;
        HideRings();
        ShowPointer();
        // The mouse may stand still while the wheel changes the size. Not when it is on the toolbar.
        (int x, int y) = Screens.Mouse;
        if (InUse.FirstOrDefault(w => w.IsMouseOver) is { } under) ShowCursor(under, new(x, y));
        if (!MouseIsOnToolbar()) Tell(what);
        SaveSoon();
        Refreshed?.Invoke();
    }

    /// <summary>A short note by the mouse.</summary>
    public void Tell(string text)
    {
        if (Settings.ShowHints) _hint.Tell(text, Settings.Color, Tools.IsSettingFadeTime(Now) ? ToolBox.FadeTimeIdle : null);
    }

    // --- Settings

    /// <summary>Call after changing <see cref="Settings"/> directly.</summary>
    public void ApplySettings()
    {
        Settings.Repair();
        Session.Style = Tools.Style;
        _halo.Set(Settings.Halo ? Settings.HaloColor : null);
        Replay.ApplySettings(Now);
        _replayTick.IsEnabled = Settings.LeagueReplays || Settings.Videos || Replay.IsConnected;
        ShowPointer();
        SaveSoon();
        KeepSoon();
        Refreshed?.Invoke();
    }

    /// <summary>
    /// Swaps in other settings. Temporary ones, and every change made to them, stay out of the user's file
    /// until the user's own settings are swapped back in.
    /// </summary>
    public void UseSettings(Settings settings, bool temporary = false)
    {
        if (_save.IsEnabled) SaveNow();
        _temporarySettings = temporary;
        Tools.Changed -= OnToolsChanged;
        Tools = new ToolBox(settings);
        Tools.Changed += OnToolsChanged;
        RegisterKeys();
        ApplySettings();
    }

    private void SaveSoon()
    {
        if (_temporarySettings) return;
        _save.Stop();
        _save.Start();
    }

    private void SaveNow()
    {
        _save.Stop();
        try { _file.Save(Settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write("Could not save settings: " + e);
        }
    }

    // --- Hotkeys

    /// <summary>While true no hotkey is taken, so the settings window can hear the user press a new one.</summary>
    public bool KeysSuspended
    {
        set
        {
            _keysSuspended = value;
            if (value)
            {
                _hotkeys.RemoveAll();
                _drawingKeysOn = _replayKeysOn = false;
            }
            else RegisterKeys();
        }
    }

    public void RegisterKeys()
    {
        _hotkeys.RemoveAll();
        _drawingKeysOn = _replayKeysOn = false;
        ConflictingKeys.Clear();
        foreach (Command command in Enum.GetValues<Command>())
        {
            if (Settings.IsForReplay(command) && !Settings.LeagueReplays && !Settings.Videos) continue;
            if (Add(command))
            {
                // Letters are only taken while drawing, but a conflict should be known now, not mid-lesson.
                if (!Settings.IsGlobal(command)) _hotkeys.Remove(command);
            }
            else ConflictingKeys.Add(command);
        }
        SetDrawingKeys(WantDrawingKeys);
        SetReplayKeys(WantReplayKeys);
    }

    private bool WantReplayKeys => !_keysSuspended && Replay.IsInView;

    private void SetReplayKeys(bool on)
    {
        if (on == _replayKeysOn) return;
        _replayKeysOn = on;
        foreach (Command command in Enum.GetValues<Command>().Where(Settings.IsForReplay))
        {
            if (on) Add(command);
            else _hotkeys.Remove(command);
        }
    }

    private bool Add(Command command)
    {
        KeyChoice key = Settings.Keys[command];
        return command == Command.Draw
            ? _hotkeys.AddHold(command, key,
                () =>
                {
                    if (_picker is not null || _editor is not null) return;
                    _wasLatched = Session.Mode == InputMode.Latched;
                    Session.DrawKeyDown(Now);
                },
                OnDrawKeyUp)
            : _hotkeys.Add(command, key, () => Run(command));
    }

    /// <summary>Says when drawing stays on, and when that ends. Holding the key needs no words.</summary>
    private void OnDrawKeyUp()
    {
        Session.DrawKeyUp(Now);
        if (Session.Surface != Surface.Live) return;
        if (!_wasLatched && Session.Mode == InputMode.Latched) Tell($"Drawing: {Tools.Tool.Name()}");
        else if (_wasLatched && Session.Mode == InputMode.Pointer) Tell("Drawing off");
    }

    private bool WantDrawingKeys => !_keysSuspended && (_picker is not null || Session.IsDrawing && Session.TypingAt is null && !MouseIsBesideBoard);

    /// <summary>
    /// A board on one monitor leaves the others usable, so someone may be typing there. The letters are
    /// theirs until the mouse comes back to the board.
    /// </summary>
    private bool MouseIsBesideBoard
    {
        get
        {
            if (Session.Surface != Surface.Board || _board.Count == 0) return false;
            (int x, int y) = Screens.Mouse;
            Int32Rect here = Screens.At(x, y);
            return _board.All(w => w.Monitor != here);
        }
    }

    private void SetDrawingKeys(bool on)
    {
        if (on == _drawingKeysOn) return;
        _drawingKeysOn = on;
        bool canLeave = !ConflictingKeys.Contains(Command.Freeze);
        foreach (Command command in Enum.GetValues<Command>())
        {
            if (Settings.IsGlobal(command) || Settings.IsForReplay(command)) continue;
            if (!on) _hotkeys.Remove(command);
            else if (Add(command) && command == Command.Leave) canLeave = true;
        }
        _hotkeys.RemoveExtras();
        if (on)
        {
            // What every other program uses. By letter, because that is how people know them.
            _hotkeys.AddExtra(0, Native.MOD_CONTROL, 'Z', () => Run(Command.Undo));
            _hotkeys.AddExtra(1, Native.MOD_CONTROL, 'Y', () => Run(Command.Redo));
            _hotkeys.AddExtra(2, Native.MOD_CONTROL | Native.MOD_SHIFT, 'Z', () => Run(Command.Redo));
        }
        if (on && !canLeave && Session.Surface != Surface.Live && Settings.GhostMode)
        {
            // Covered screen, no key to leave and no toolbar button either: do not trap the user.
            Settings.GhostMode = false;
            ApplySettings();
            Problem?.Invoke("Other apps own the keys that leave this screen, so the toolbar is back. Use its cursor button.");
        }
    }

    // --- Freezing

    private async Task ToggleFreezeAsync()
    {
        if (IsCapturing) return;
        _editor?.Finish(keep: true);
        if (Session.Surface == Surface.Live) await FreezeAsync();
        else Session.Escape(Now);
    }

    private async Task FreezeAsync()
    {
        IsCapturing = true;
        try
        {
            // Take our ink off the live screen and let that reach the monitor, or it would end up inside the picture.
            Replay.LookAgain(Now, pressed: false);
            HideRings();
            bool hadInk = Session.LiveInk.Strokes.Count > 0 || Session.ActiveStroke is not null;
            Sync();
            if (hadInk)
            {
                int asked = _leaveRequests;
                await FramesAsync(3);
                // The user or Windows may have changed the plan during those frames.
                if (asked != _leaveRequests || Session.Surface != Surface.Live || _picker is not null || Session.TypingAt is not null) return;
            }
            List<(Int32Rect Monitor, BitmapSource Picture)> screens = CaptureScreens(withInk: false);
            if (await ShowStillAsync(screens, ToKeep(screens), () => Session.Freeze(Now))) Tell($"Frozen. {NameOfKey(Command.Freeze)} goes back");
        }
        catch (Exception e)
        {
            Log.Write("Freeze failed: " + e);
            Session.EnvironmentChanged(Now);
            Problem?.Invoke("The screen could not be frozen. Drawing on the live screen still works.");
        }
        finally
        {
            IsCapturing = false;
            Sync(); // brings the live ink back if there was no freeze
        }
    }

    /// <returns>False if the user left before it was on screen.</returns>
    private async Task<bool> ShowStillAsync(IEnumerable<(Int32Rect Monitor, BitmapSource Picture)> screens, IReadOnlyList<KeptScreen> kept, Action enter)
    {
        List<ScreenWindow> windows = [.. screens.Select(s => Listen(ScreenWindow.Still(s.Monitor, s.Picture)))];
        _frozen = windows;
        _frozenKept = kept;
        foreach (ScreenWindow w in windows) w.ShowCloaked(true);
        enter();
        ShowPointer(); // entering ends an erase with the right button
        if (Settings.PauseVideoOnFreeze && !Replay.PauseForFreeze()) _media.Pause();
        await FramesAsync(2);

        if (_frozen != windows || !Session.HasFrozenScreen) return false; // Esc came first
        foreach (ScreenWindow w in windows) w.SetCloaked(false);
        FrozenVisible = true;
        RaiseFloating();
        Sync();
        return true;
    }

    /// <summary>Brings back the frozen screen that was left last, with its marks. Again to return.</summary>
    private async Task RecallAsync()
    {
        if (IsCapturing) return;
        _editor?.Finish(keep: true);
        if (Session.Surface == Surface.Frozen && Session.IsRecalled) Session.Escape(Now);
        else if (Session.Surface != Surface.Live) Tell("Go back to the live screen first");
        else if (_still is null) Tell(Session.LiveInk.IsReplay ? $"Drawings here stay with their moment. {NameOfKey(Command.PreviousDrawing)} goes back to them" : "There is no frozen drawing yet");
        else if (!_still.Kept.Select(s => ToRect(s.Monitor)).ToHashSet().SetEquals(Screens.All())) Tell("The drawing needs the monitors it was made on");
        else
        {
            IsCapturing = true;
            try
            {
                Replay.LookAgain(Now, pressed: false);
                HideRings();
                (Still still, int asked) = (_still, _leaveRequests);
                List<(Int32Rect Monitor, BitmapSource Picture)> screens = still.Screens ?? await ReadPicturesAsync(still.Kept);
                if (asked != _leaveRequests || _still != still || Session.Surface != Surface.Live || _picker is not null || Session.TypingAt is not null) return; // called off while reading
                if (await ShowStillAsync(screens, still.Kept, () => Session.Recall(Now))) Tell($"Your last frozen drawing. {NameOfKey(Command.LastFrozen)} goes back");
            }
            catch (Exception e)
            {
                Log.Write("Bringing the drawing back failed: " + e);
                Session.EnvironmentChanged(Now);
                Problem?.Invoke("The last frozen drawing could not be shown.");
            }
            finally
            {
                IsCapturing = false;
                Sync();
            }
        }
    }

    /// <param name="withInk">False leaves our own marks out, or they would be baked into a frozen picture.</param>
    private List<(Int32Rect Monitor, BitmapSource Picture)> CaptureScreens(bool withInk)
    {
        SetCloaked(true);
        try
        {
            // Windows has to compose a frame without them. The first flush may end a frame already begun.
            Native.DwmFlush();
            Native.DwmFlush();
            return [.. Screens.All().Select(m => (m, Lessons.IsRecording ? Screens.WithoutFrame(Screens.Capture(m)) : Screens.Capture(m)))];
        }
        finally
        {
            SetCloaked(false);
        }

        void SetCloaked(bool cloaked)
        {
            _hint.SetCloaked(cloaked);
            if (withInk) return;
            _halo.SetCloaked(cloaked);
            foreach (ScreenWindow w in _live) w.SetCloaked(cloaked);
        }
    }

    private void SaveRecap(List<ScreenWindow> windows)
    {
        if (!Settings.Recap) return;
        string folder = Path.Combine(Settings.RecapFolder, DateTime.Now.ToString("yyyy-MM-dd"));
        _recaps.RemoveAll(t => t.IsCompleted);
        foreach (ScreenWindow w in windows.Where(w => w.Ink.HasMarks))
            _recaps.Add(Save(Pictures.SaveAsync(w.Ink.ToImage(), folder, DateTime.Now.ToString("HH-mm-ss"))));

        async Task<bool> Save(Task<string?> picture)
        {
            // Not resumed on the interface thread, because quitting waits there for this.
            if (await picture.ConfigureAwait(false) is not null) return true;
            _ = _dispatcher.BeginInvoke(() =>
            {
                if (_still is not null) _still = _still with { Saved = -1 }; // tried again if the user brings it back
                Problem?.Invoke($"A lesson picture could not be saved in {folder}. Check the folder in Settings.");
            });
            return false;
        }
    }

    /// <summary>Call before the windows close: keeps the lesson picture of a screen that is still frozen, the settings and the drawings of a replay.</summary>
    /// <returns>What could not be saved, to tell the user.</returns>
    public IReadOnlyList<string> PrepareToQuit()
    {
        BackToLive();
        if (_save.IsEnabled) SaveNow();
        KeepNow(); // saved while we wait for the others
        var lost = new List<string>();
        var waited = Stopwatch.StartNew();
        if (!Lessons.Close(TimeSpan.FromSeconds(3))) lost.Add("The recorded lesson is not finished yet. That happens the next time tailspen starts. Nothing is lost.");
        if (!Replay.Close(Now)) lost.Add("The last drawings of the replay could not be saved.");
        bool finished = Task.WaitAll([.. _recaps], TimeSpan.FromSeconds(Math.Max(0.2, 4 - waited.Elapsed.TotalSeconds))); // the watchdog ends a longer wait
        if (!finished || !_recaps.All(r => r.Result)) lost.Add($"The last lesson picture could not be saved in {Settings.RecapFolder}.");
        if (_kept?.Flush(TimeSpan.FromSeconds(Math.Max(0.2, 4 - waited.Elapsed.TotalSeconds))) == false) lost.Add("The last frozen drawing or a board could not be saved.");
        return lost;
    }

    // --- Screenshots

    private async void TakeScreenshot()
    {
        if (_shooting || IsCapturing) return;
        _editor?.Finish(keep: true);
        // The ring around the mouse is no drawing and should not be in the picture.
        _shooting = true;
        HideRings();
        try { await FramesAsync(2); }
        finally { _shooting = false; }
        if (IsCapturing) return; // a freeze began meanwhile
        List<(Int32Rect Monitor, BitmapSource Picture)> screens;
        try { screens = CaptureScreens(withInk: true); }
        catch (Exception e)
        {
            Log.Write("Screenshot failed: " + e);
            Problem?.Invoke("The screenshot could not be taken.");
            return;
        }

        if (Settings.ScreenshotWholeScreen)
        {
            (int x, int y) = Screens.Mouse;
            Int32Rect here = Screens.At(x, y);
            Deliver(screens.First(s => s.Monitor == here).Picture);
            return;
        }
        _picker = new RegionPicker(screens, picture =>
        {
            _picker = null;
            SetDrawingKeys(WantDrawingKeys);
            if (picture is not null) Deliver(picture);
        });
        SetDrawingKeys(WantDrawingKeys);
        Tell("Drag over the part you want");
    }

    private async void Deliver(BitmapSource picture)
    {
        bool copied = Pictures.Copy(picture);
        string? file = Settings.ScreenshotSaves
            ? await Pictures.SaveAsync(picture, Settings.ScreenshotFolder, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"))
            : null;
        Tell((copied, file) switch
        {
            (true, not null) => "Copied and saved",
            (true, null) => Settings.ScreenshotSaves ? "Copied, but could not be saved" : "Copied",
            (false, not null) => "Saved",
            _ => "The screenshot could not be kept",
        });
    }

    // --- Making the screen match the session

    /// <summary>Safe to call at any time.</summary>
    private void Sync()
    {
        if (!Session.HasFrozenScreen && _frozen.Count > 0)
        {
            KeepStill();
            _frozenInk = null;
            foreach (ScreenWindow w in _frozen) w.Close();
            _frozen = [];
            _frozenKept = [];
            FrozenVisible = false;
            _media.Resume();
            Replay.ResumeAfterFreeze();
        }
        SyncBoard();
        SyncEditor();

        // Until the still is on screen the live windows act for it, so no click slips through to the app.
        bool standIn = Session.Surface == Surface.Frozen && !FrozenVisible;
        bool drawLive = Session.Surface == Surface.Live && Session.IsDrawing;
        if (drawLive && !_drawingLive) RaiseLive(); // not when standing in
        _drawingLive = drawLive;
        foreach (ScreenWindow w in _live) w.SetDrawing(drawLive || standIn);
        bool blank = IsCapturing && Session.Surface == Surface.Live;
        if (blank) foreach (ScreenWindow w in _live) w.Ink.Sync([], null);
        else Show(_live, standIn ? Session.FrozenInk : Session.LiveInk);
        Show(_frozen, Session.FrozenInk);
        if (Session.HasFrozenScreen) _frozenInk = Session.FrozenInk;
        KeepSoon();
        Show(_board, Session.BoardInk);

        SetDrawingKeys(WantDrawingKeys);
        _boardWatch.IsEnabled = Session.Surface == Surface.Board && _board.Count < _live.Count;
        _fade.IsEnabled = Session.LiveInk.HasFadingStrokes;
        if (!Session.IsDrawing) HideRings();
        Refreshed?.Invoke();

        void Show(List<ScreenWindow> windows, InkDocument ink)
        {
            Stroke? active = windows == InUse ? Session.ActiveStroke : null;
            foreach (ScreenWindow w in windows)
            {
                w.Ink.Sync(ink.Strokes, active);
                w.Ink.UpdateFading(ink, Now);
            }
        }
    }

    /// <summary>A frozen screen was left. Its marks go to the recap, and the whole of it stays at hand if it was not on a replay.</summary>
    private void KeepStill()
    {
        if (Session.LastFrozen is not { } last || last != _frozenInk)
        {
            SaveRecap(_frozen);
            if (Session.LastFrozen is null) _still = null; // it came back and was cleared
            return;
        }
        bool isNew = _still?.Ink != last;
        int saved = isNew ? -1 : _still!.Saved;
        if (Settings.Recap && saved != last.Version) // not twice if it came back and nothing changed
        {
            SaveRecap(_frozen);
            saved = last.Version;
        }
        _still = new(last, _frozenKept, [.. _frozen.Select(w => (w.Monitor, w.Picture!))], saved);
        if (isNew) Tell($"{NameOfKey(Command.LastFrozen)} brings the drawing back");
    }

    /// <summary>The windows that take the mouse right now.</summary>
    private List<ScreenWindow> InUse => Session.Surface switch
    {
        Surface.Board => _board,
        Surface.Frozen when FrozenVisible => _frozen,
        _ => _live,
    };

    private void SyncBoard()
    {
        BoardColor? wanted = Session.Surface == Surface.Board ? Session.Board : null;
        if (wanted == _boardShown) return;
        List<ScreenWindow> old = _board;
        _boardShown = wanted;
        _board = [];
        if (wanted is { } color)
        {
            (int x, int y) = Screens.Mouse;
            IEnumerable<Int32Rect> monitors = Settings.BoardOnAllMonitors ? Screens.All() : [Screens.At(x, y)];
            _board = [.. monitors.Select(m => Listen(ScreenWindow.Board(m, color)))];
            foreach (ScreenWindow w in _board) w.ShowCloaked(false);
            ShowPointer();
            RaiseFloating();
        }
        foreach (ScreenWindow w in old) w.Close();
    }

    private void SyncEditor()
    {
        if (Session.TypingAt is { } at && _editor is null)
        {
            _editor = new TextEditor(at, Session.Style, (text, end) =>
            {
                _editor = null;
                Session.FinishTyping(text, end, Now);
            });
            _editor.Open();
        }
        else if (Session.TypingAt is null && _editor is { } editor) editor.Finish(keep: false);
    }

    private void RaiseFloating()
    {
        _halo.Raise();
        RaiseToolbar();
        Keys.Raise();
        Lessons.Raise();
    }

    private void OpenLiveWindows()
    {
        foreach (ScreenWindow w in _live) w.Close();
        _live = [.. Screens.All().Select(m => Listen(ScreenWindow.Live(m)))];
        foreach (ScreenWindow w in _live) w.ShowCloaked(false);
        ShowPointer();
        RaiseFloating();
    }

    // --- Mouse

    private ScreenWindow Listen(ScreenWindow w)
    {
        w.Pressed += p =>
        {
            if (!BeginMark(w)) return;
            w.Ink.ShowRing(null, 0);
            Session.PointerDown(p, Now, GroundAt(p, w));
        };
        w.RightPressed += p =>
        {
            if (!BeginMark(w)) return;
            Session.PointerDown(p, Now, eraser: Settings.For(Tool.Eraser).Size);
            ShowPointer();
            ShowCursor(w, p);
        };
        w.Moved += p =>
        {
            bool shift = (Native.GetAsyncKeyState(Native.VK_SHIFT) & 0x8000) != 0;
            Session.PointerMove(p, Now, shift);
            if (Session.ActiveStroke is { } stroke)
                foreach (ScreenWindow each in InUse) each.Ink.UpdateStroke(stroke); // it can cross monitors
            ShowCursor(w, p);
        };
        w.MouseGone += () => w.Ink.ShowRing(null, 0);
        w.Released += p =>
        {
            Session.PointerMove(p, Now, (Native.GetAsyncKeyState(Native.VK_SHIFT) & 0x8000) != 0);
            EndMark();
            ShowCursor(w, p);
        };
        w.Interrupted += EndMark;
        w.Wheel += notches =>
        {
            Session.MouseUsed();
            if (!Session.IsErasing) Tools.Wheel(notches, Now);
        };
        return w;

        void EndMark()
        {
            bool erased = Session.IsErasing;
            Session.PointerUp(Now);
            if (!erased) return;
            HideRings();
            ShowPointer();
        }
    }

    /// <returns>False if the press only finished a text.</returns>
    private bool BeginMark(ScreenWindow w)
    {
        if (_editor is { } editor)
        {
            editor.Finish(keep: true); // a click beside the text finishes it and does nothing else
            return false;
        }
        _hint.Clear();
        CloseOptions();
        Keys.MakeRoom();
        Tools.EndFadeTime();
        // The user may have switched programs a moment ago, and the mark has to go to the right one.
        Replay.LookAgain(Now, pressed: true);
        return true;
    }

    /// <summary>Gives every sheet the pointer of the tool in use.</summary>
    private void ShowPointer()
    {
        System.Windows.Input.Cursor pointer = InkCursor.For(Session.IsErasing ? Tool.Eraser : Tools.Tool, Settings.Color, Tools.Current.Size);
        foreach (ScreenWindow w in _live.Concat(_frozen).Concat(_board))
            if (w.Cursor != pointer) w.Cursor = pointer;
    }

    /// <summary>The camera a zone drawn here has to match.</summary>
    private GroundView GroundAt(InkPoint p, ScreenWindow w) => Session.Surface == Surface.Board ? GroundView.Flat :
        GroundView.League(Replay.PictureAt(p) ?? new Area(w.Monitor.X, w.Monitor.Y, w.Monitor.Width, w.Monitor.Height));

    /// <summary>Shows how large the eraser, brush or zone is, where the mouse is.</summary>
    private void ShowCursor(ScreenWindow w, InkPoint p)
    {
        if (!Session.IsDrawing || _shooting) return;
        if (Session.IsErasing) w.Ink.ShowRing(p, Settings.For(Tool.Eraser).Size);
        else if (Tools.Tool is Tool.Eraser or Tool.Area or Tool.Highlighter) w.Ink.ShowRing(p, Tools.Current.Size);
        else if (Tools.Tool.IsOnGround() && Session.ActiveStroke is null)
            w.Ink.ShowZone(GroundZone.Outline(GroundAt(p, w), Tools.Tool, p, p, Tools.Current.Size));
    }

    private void HideRings()
    {
        foreach (ScreenWindow w in _live.Concat(_frozen).Concat(_board)) w.Ink.ShowRing(null, 0);
    }

    // --- Things that happen to the PC

    private void OnDisplayChanged(object? sender, EventArgs e) => ResetScreens();
    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect) PauseLesson();
        ResetScreens();
    }
    private void OnPowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) PauseLesson();
        if (e.Mode != PowerModes.StatusChange) ResetScreens(); // StatusChange is only the battery
    }

    /// <summary>Nobody is in front of the screen, so the microphone has to close. Only the user starts it again.</summary>
    private void PauseLesson() => _dispatcher.BeginInvoke(Lessons.PauseForAbsence);

    private void ResetScreens() => _dispatcher.BeginInvoke(() =>
    {
        _picker?.Cancel();
        Replay.ForgetPause();
        _media.Forget(); // the video should not start playing behind the lock screen
        BackToLive();
        OpenLiveWindows();
        Sync();
        ScreensReset?.Invoke();
        Lessons.Place();
    });

    /// <summary>
    /// Waits until that many frames have really been drawn. WPF can raise Rendering several times within a millisecond
    /// for a single frame, so counting events alone returns before anything has reached the screen.
    /// </summary>
    private static async Task FramesAsync(int count)
    {
        // Go on after the frame, not in the middle of it: windows opened while WPF draws come out blank.
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = Stopwatch.StartNew();
        TimeSpan last = TimeSpan.MinValue;
        int seen = 0;
        void OnFrame(object? s, EventArgs e)
        {
            TimeSpan time = ((RenderingEventArgs)e).RenderingTime;
            if (time != last) seen++;
            last = time;
            if (seen >= count && clock.ElapsedMilliseconds >= count * FrameMs) done.TrySetResult();
        }
        CompositionTarget.Rendering += OnFrame;
        try { await done.Task; }
        finally { CompositionTarget.Rendering -= OnFrame; }
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerChanged;
        if (_save.IsEnabled) SaveNow();
        _fade.Stop();
        _replayTick.Stop();
        Lessons.Close(TimeSpan.FromSeconds(1)); // also after an error, or the microphone would stay open behind the message
        Replay.Dispose();
        _boardWatch.Stop();
        try { KeepNow(); } // after an error too, when nobody prepared to quit
        catch (Exception e) { Log.Write("The last drawing could not be kept: " + e); }
        _kept?.Flush(TimeSpan.FromSeconds(1));
        _kept?.Dispose();
        _hotkeys.Dispose();
    }
}
