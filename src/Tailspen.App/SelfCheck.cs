using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using Tailspen.App.Recording;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// Proves tailspen works on this computer by using it like a person would: real key and mouse events in,
/// real screen pixels out. The build server runs it on every change, and the user can run it from the tray.
/// </summary>
internal sealed class SelfCheck
{
    private const ushort DrawScan = 0x29, CtrlScan = 0x1D, ShiftScan = 0x2A, EscScan = 0x01, SpaceScan = 0x39, ClearScan = 0x2E, AltScan = 0x38, RecordScan = 0x0B, PauseScan = 0x0A;
    private const double GoalMs = 30;

    private readonly Controller _app;
    private readonly Toolbar _toolbar;
    private readonly string? _pictures;
    private readonly StringBuilder _report = new();
    private readonly Process _target;  // stands in for the video player
    private nint _targetWindow;
    private Int32Rect _area;           // the target's middle, in physical pixels
    private bool _passed = true;
    private string _files = "";        // where recap and screenshots go during the check
    private bool _fast = true;

    private SelfCheck(Controller app, Toolbar toolbar, string? pictures)
    {
        _app = app;
        _toolbar = toolbar;
        _pictures = pictures;
        _target = Process.Start(Environment.ProcessPath!, [CheckTarget.Argument, Environment.ProcessId.ToString()]);
    }

    /// <param name="pictures">A folder for pictures of the app, or null.</param>
    /// <summary>Call on the interface thread. The checks run on another one, so the interface stays live.</summary>
    public static async Task<(bool Passed, string Report)> RunAsync(Controller app, Toolbar toolbar, string? pictures)
    {
        // The checks assume the starting keys and tools. The user's own settings come back afterwards.
        Settings own = app.Settings;
        bool wasTemporary = app.HasTemporarySettings;
        string files = Directory.CreateTempSubdirectory("tailspen-check").FullName;
        app.BackToLive(); // a drawing on a frozen screen becomes the last one, and comes back too
        Action giveDrawingBack = app.LendDrawings(Path.Combine(files, "kept"));
        app.UseSettings(new Settings
        {
            GhostMode = true, ShowHints = false, PauseVideoOnFreeze = false, Videos = false,
            Recap = true, RecapFolder = files, ScreenshotSaves = true, ScreenshotFolder = files, KeysShown = true,
            RecordMicrophone = "", LessonFolder = files, // the check never listens, except for the pictures
        }, temporary: true);
        var check = new SelfCheck(app, toolbar, pictures) { _files = files };
        try
        {
            await Task.Run(check.Run);
        }
        catch (Exception e)
        {
            check.Check("finished without an error", false, e.ToString());
        }
        finally
        {
            Key(DrawScan, up: true);
            Key(CtrlScan, up: true);
            Key(AltScan, up: true);
            app.Lessons.Close(TimeSpan.FromSeconds(3));
            Mouse(Native.MOUSEEVENTF_LEFTUP);
            app.Session.EnvironmentChanged(app.Now);
            giveDrawingBack();
            check._target.Kill();
            app.UseSettings(own, wasTemporary);
            try { Directory.Delete(files, recursive: true); } catch (IOException) { }
        }
        check._report.Insert(0, (check._passed ? "ALL CHECKS PASSED" : "SOME CHECKS FAILED") + (check._fast ? ", SPEED GOAL MET\n\n" : ", SPEED GOAL NOT MET\n\n"));
        return (check._passed, check._report.ToString());
    }

    private void Run()
    {
        Note($"tailspen {typeof(SelfCheck).Assembly.GetName().Version}, {RuntimeInformation.OSDescription}, {DateTime.Now:yyyy-MM-dd HH:mm}");
        Note($"Monitors: {string.Join("; ", Ui(Screens.All).Select(m => $"{m.Width}x{m.Height} at {m.X},{m.Y}"))}");
        Note($"Graphics tier: {Ui(() => RenderCapability.Tier >> 16)} (2 means full hardware drawing)");
        Note("");
        FindTarget();
        Check("no other app owns our keys", _app.ConflictingKeys.Count == 0, string.Join(", ", _app.ConflictingKeys));

        // Pointer mode
        Click(0.5, 0.9);
        Check("clicks reach the app underneath", Clicks == 1);
        Check("the app underneath has the keyboard", TargetInFront());

        // Hold to draw
        int clicks = Clicks;
        Hold(() => Drag(0.1, 0.2, 0.9, 0.2));
        Check("holding the key draws", Strokes() == 1 && IsInk(0.5, 0.2), $"{Strokes()} marks, middle pixel {Describe(0.5, 0.2)}");
        Check("drawing does not click the app underneath", Clicks == clicks);
        Check("releasing the key stops drawing", Soon(() => !_app.Session.IsDrawing), Ui(() => $"mode {_app.Session.Mode}, key {Native.GetAsyncKeyState((int)new KeyChoice(DrawScan).VirtualKey()):X4}"));
        Check("drawing does not take the keyboard", TargetInFront());
        Press(SpaceScan);
        Check("Space still reaches the app after drawing", Spaces == 1);
        Click(0.5, 0.2);
        Check("clicks go through ink", Clicks == clicks + 1);
        Thread.Sleep(3300);
        Check("ink fades by itself", Strokes() == 0 && IsWhite(0.5, 0.2), Describe(0.5, 0.2));

        // Tap to keep drawing on
        nint arrow = Pointer();
        Press(DrawScan);
        Check("tapping turns drawing on", Soon(() => _app.Session.Mode == InputMode.Latched), Ui(() => $"mode {_app.Session.Mode}"));
        Check("the pointer shows it without moving the mouse", Soon(() => Pointer() != arrow));
        nint pen = Pointer();
        Press(0x1F); // the next color
        Check("the pointer shows the color", Soon(() => Pointer() != pen && Pointer() != arrow));
        Press(0x1E);
        Press(EscScan);
        Check("Esc turns drawing off", Soon(() => !_app.Session.IsDrawing));
        Check("the pointer is the usual one again", Soon(() => Pointer() == arrow));

        // Freeze
        Hold(() => Drag(0.1, 0.4, 0.9, 0.4));
        PressFreezeAndWait(true);
        Check("the screen freezes", Ui(() => _app.FrozenVisible));
        Check("live ink moves onto the frozen screen", Strokes() == 1 && IsInk(0.5, 0.4), Describe(0.5, 0.4));
        Press(ClearScan);
        Check("ink was not baked into the picture", Soon(() => IsWhite(0.5, 0.4)), Describe(0.5, 0.4));
        MakeTargetBlue(true);
        Settle();
        Check("the frozen picture hides changes behind it", IsWhite(0.5, 0.7), Describe(0.5, 0.7));
        Drag(0.1, 0.6, 0.9, 0.6);
        Thread.Sleep(3300);
        Check("ink on a frozen screen stays", Strokes() == 1 && IsInk(0.5, 0.6), Describe(0.5, 0.6));
        Check("a frozen screen does not take the keyboard", TargetInFront());
        Press(EscScan);
        Settle();
        Check("Esc returns to the live screen", !Ui(() => _app.Session.IsDrawing) && !IsWhite(0.5, 0.7) && !IsInk(0.5, 0.6), Describe(0.5, 0.7));
        PressAlt(DrawScan);
        Check("the last frozen drawing comes back", Soon(() => _app.FrozenVisible) && Strokes() == 1 && IsWhite(0.5, 0.7) && IsInk(0.5, 0.6), Describe(0.5, 0.6));
        using (var disk = new KeptDrawings(Path.Combine(_files, "kept"), _ => { }))
        {
            Check("the frozen drawing is kept on disk", Soon(() => disk.LoadFrozen() is { Strokes.Count: 1 } kept &&
                kept.Screens.All(k => Pictures.Read(Path.Combine(disk.Folder, k.File!)).PixelWidth == (int)k.Monitor.Width)));
        }
        PressWithControl(0x2C);
        Check("Ctrl + Z undoes, also there", Strokes() == 0);
        PressWithControl(0x15);
        Check("Ctrl + Y brings it back", Strokes() == 1);
        DragTo(X(0.5), Y(0.55), X(0.5), Y(0.65), Native.MOUSEEVENTF_RIGHTDOWN, Native.MOUSEEVENTF_RIGHTUP);
        Settle();
        Check("the right button erases", Strokes() == 0 && IsWhite(0.5, 0.6), Describe(0.5, 0.6));
        PressAlt(DrawScan);
        Check("the same key leaves it", Soon(() => _app.Session.Surface == Surface.Live));
        clicks = Clicks;
        PressFreezeAndWait(true);
        PressFreezeAndWait(false);
        Check("the freeze key also unfreezes", Ui(() => _app.Session.Surface) == Surface.Live);
        MakeTargetBlue(false);
        Settle();

        // Two buttons at once: the app underneath must not hear of either
        Key(DrawScan);
        Thread.Sleep(120);
        MoveTo(X(0.2), Y(0.3));
        Mouse(Native.MOUSEEVENTF_LEFTDOWN);
        MoveTo(X(0.5), Y(0.3));
        Mouse(Native.MOUSEEVENTF_RIGHTDOWN);
        Key(DrawScan, up: true);
        Thread.Sleep(60);
        Mouse(Native.MOUSEEVENTF_LEFTUP);
        Settle();
        Check("drawing goes on until both buttons are up", Ui(() => _app.Session.IsDrawing));
        Mouse(Native.MOUSEEVENTF_RIGHTUP);
        Check("then it ends", Soon(() => !_app.Session.IsDrawing && _app.Session.ActiveStroke is null) && Strokes() == 1 && Clicks == clicks);
        Thread.Sleep(3300);

        // Every monitor
        foreach (Int32Rect m in Ui(Screens.All))
        {
            (int x, int y) = (m.X + m.Width / 2, m.Y + m.Height / 2);
            bool clean = !IsInkAt(x, y);
            Hold(() => DragTo(x - 60, y, x + 60, y));
            Check($"ink lands correctly on the {m.Width}x{m.Height} monitor", clean && IsInkAt(x, y), $"#{PixelAt(x, y):X6}");
            Thread.Sleep(3300);
        }

        Tools();
        if (_pictures is not null) TakePictures();

        RecapAndScreenshot();
        RecordLesson();

        // Speed
        Press(DrawScan);
        Speed("one long mark", []);
        Speed("one long mark while ten others fade", [.. Enumerable.Range(0, 10).Select(i => 0.05 + i * 0.05)]);
        Press(EscScan);

        Note("");
        Note("Not checked here, please try by hand: pausing the video, the toolbar's buttons, dragging the toolbar,");
        Note("recording your voice, changing hotkeys, the ring around the mouse, starting with Windows, and drawing over a League replay.");
    }

    /// <summary>The first start unpacks the program again, which can take a while.</summary>
    private void FindTarget()
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 30)
        {
            _target.Refresh();
            _targetWindow = _target.MainWindowHandle;
            if (_targetWindow != 0 && TargetReport() is { Length: > 7 } r)
            {
                _area = new Int32Rect(r[4], r[5], r[6], r[7]);
                Settle();
                return;
            }
            Thread.Sleep(100);
        }
        throw new TimeoutException("The window that stands in for the video player did not open.");
    }

    private int SavedPictures => Directory.GetFiles(_files, "*.png", SearchOption.AllDirectories).Length;

    private void RecapAndScreenshot()
    {
        int recaps = SavedPictures;
        PressFreezeAndWait(true);
        Press(EscScan);
        Check("the recap skips a frozen screen without marks", SavedPictures == recaps);
        PressFreezeAndWait(true);
        Drag(0.1, 0.2, 0.9, 0.2);
        Press(EscScan);
        Check("the recap saves a frozen drawing once", Soon(() => SavedPictures == recaps + 1), $"{SavedPictures - recaps} files");

        Press(DrawScan);
        PressWith(0x1F, shift: true);
        Settle();
        Drag(0.1, 0.1, 0.6, 0.6);
        Check("a screenshot of an area is saved", Soon(() => SavedPictures == recaps + 2), $"{SavedPictures - recaps - 1} files");
        Press(EscScan);
    }

    /// <summary>Records a short lesson with a pause in it, then looks at the pictures in the file.</summary>
    private void RecordLesson()
    {
        RecorderCard card = _app.Lessons;
        Ui(() => { (_app.Settings.RecorderX, _app.Settings.RecorderY) = (X(1), Y(0.55)); return 0; }); // over the white target
        PressAlt(RecordScan);
        Check("the recording card opens", Soon(() => card.IsVisible && !card.IsRecording));
        if (_pictures is not null)
        {
            if (SoundSource.Microphones() is [var first, ..]) Ui(() => { card.ChooseVoice(first.Id); return 0; });
            Thread.Sleep(1500);
            SaveCard("recording-choices");
        }
        PressAlt(RecordScan);
        Check("the recording starts", Soon(() => card.IsRunning, 15), Ui(() => card.Message));
        Hold(() => Drag(0.1, 0.25, 0.4, 0.25));
        Thread.Sleep(400);
        if (_pictures is not null) SaveCard("recording-running");
        PressFreezeAndWait(true);
        Drag(0.1, 0.45, 0.4, 0.45);
        Thread.Sleep(600);
        Check("the card stays above a frozen screen", Ui(() => card.IsOnTop));
        PressAlt(PauseScan);
        Check("the recording pauses", Soon(() => card.IsPaused));
        TimeSpan paused = Ui(() => card.Length);
        Press(EscScan);
        MakeTargetBlue(true);
        Thread.Sleep(1200);
        MakeTargetBlue(false);
        Settle();
        Check("its clock stands still in a pause", Ui(() => card.Length) == paused);
        PressAlt(PauseScan);
        Thread.Sleep(900);
        TimeSpan length = Ui(() => card.Length);
        PressAlt(RecordScan);
        Check("the lesson is saved", Soon(() => card.Last is { Files.Count: 1, Problem: null }, 15), Ui(() => card.Message));
        if (_pictures is not null) SaveCard("recording-saved");
        Ui(() => { card.Toggle(); card.Toggle(); return 0; }); // opens the choices and closes them
        if (Ui(() => card.Last) is not { Files: [string file, ..] } lesson) return;
        Check("its length leaves out the pause", Math.Abs((lesson.Length - length).TotalSeconds) < 1, $"{lesson.Length} and {length}");
        if (_pictures is not null) File.Copy(file, Path.Combine(_pictures, "lesson.mp4"));

        Int32Rect m = Ui(Screens.All).First(m => _area.X >= m.X && _area.X < m.X + m.Width && _area.Y >= m.Y && _area.Y < m.Y + m.Height);
        bool live = false, frozen = false, blue = false, cardSeen = false, frame = false;
        string colors = "";
        foreach (VideoPicture p in VideoPicture.Read(file, lesson.Length, TimeSpan.FromSeconds(0.2)))
        {
            uint At(double x, double y) => p.At((X(x) - m.X) / (double)m.Width, (Y(y) - m.Y) / (double)m.Height);
            live |= Red(At(0.25, 0.25));
            frozen |= Red(At(0.25, 0.45));
            blue |= (At(0.5, 0.1) & 0xFF) > 200 && At(0.5, 0.1) >> 16 < 60;
            frame |= p.At(0.0005, 0.5) is var c && c >> 16 > 180 && (c >> 8 & 0xFF) > 150 && (c & 0xFF) < 100;
            cardSeen |= At(0.9, 0.6) >> 16 < 200;
            colors += $" {At(0.25, 0.25):X6}";
        }
        Check("the video shows marks on the live screen", live, colors);
        Check("the video shows marks on a frozen screen", frozen);
        Check("nothing from the pause is in the video", !blue);
        Check("the recording card is not in the video", !cardSeen);
        Check("Windows' yellow frame is not in the video", !frame);

        static bool Red(uint c) => c >> 16 > 170 && (c >> 8 & 0xFF) < 120 && (c & 0xFF) < 120;
    }

    private void SaveCard(string name) => Pictures.SaveAsync(Ui(() => _app.Lessons.Picture()), _pictures!, name).Wait();
    private void SaveWindow(string name, FloatingWindow window) => Pictures.SaveAsync(Ui(window.Picture), _pictures!, name).Wait();

    private static void PressAlt(ushort scan)
    {
        Key(AltScan);
        Press(scan);
        Key(AltScan, up: true);
        Settle();
    }

    /// <summary>
    /// Time from a mouse movement until ink is on screen at that spot. Reading the screen can itself wait
    /// for a frame, so this errs on the slow side. It does not include the monitor's own delay.
    /// </summary>
    private void Speed(string name, double[] others)
    {
        foreach (double y in others) Drag(0.1, y, 0.9, y);
        if (others.Length == 0)
        {
            var reading = Stopwatch.StartNew();
            for (int i = 0; i < 50; i++) PixelAt(X(0.5), Y(0.5));
            Note($"  Reading the screen takes {reading.Elapsed.TotalMilliseconds / 50:F0} ms here. The times below include that.");
        }
        var times = new List<double>();
        int missed = 0;
        const int steps = 100;
        MoveTo(X(0.05), Y(0.8));
        Mouse(Native.MOUSEEVENTF_LEFTDOWN);
        Thread.Sleep(30);
        for (int i = 1; i <= steps; i++)
        {
            int x = X(0.05 + 0.9 * i / steps), y = Y(0.8 + 0.1 * Math.Sin(i / 8.0));
            var timer = Stopwatch.StartNew();
            MoveTo(x, y);
            while (!IsInkAt(x, y) && timer.ElapsedMilliseconds < 500) { }
            if (timer.ElapsedMilliseconds < 500) times.Add(timer.Elapsed.TotalMilliseconds);
            else if (++missed == 10) break;   // broken, and each miss costs half a second
        }
        Mouse(Native.MOUSEEVENTF_LEFTUP);
        times.Sort();
        if (times.Count == 0)
        {
            Check($"speed, {name}", false, "ink never appeared");
            return;
        }
        double p95 = times[(int)(times.Count * 0.95)];
        _fast &= p95 <= GoalMs;
        Check($"speed, {name}: ink always appears", missed == 0, $"{missed} of the first {times.Count + missed} missing");
        // Reported, not a pass or fail: on the build server reading the screen alone takes up to 29 ms, so the goal is
        // out of reach there even without tailspen. The goal is for the user's PC.
        Note($"  SPEED {name}: half within {times[times.Count / 2]:F0} ms, 95% within {p95:F0} ms. Goal {GoalMs} ms: {(p95 <= GoalMs ? "met" : "NOT met")}");
        Thread.Sleep(3300);
    }

    /// <summary>Draws one mark with every tool on a frozen screen and checks that something appeared where it should.</summary>
    private void Tools()
    {
        PressFreezeAndWait(true);
        int marks = 0;
        void Try(string name, ushort key, bool shift, Action act, double x, double y, bool see)
        {
            uint before = PixelAt(X(x), Y(y));
            PressWith(key, shift);
            act();
            Settle();
            Check($"{name} works", Strokes() == ++marks && PixelAt(X(x), Y(y)) != before == see, $"{Strokes()} marks instead of {marks}, pixel {Describe(x, y)}");
            marks = Strokes();
        }
        Try("highlighter", 0x11, false, () => Drag(0.05, 0.1, 0.4, 0.1), 0.2, 0.1, true);
        Try("arrow", 0x12, false, () => Drag(0.05, 0.25, 0.4, 0.25), 0.2, 0.25, true);
        Try("line", 0x12, true, () => Drag(0.05, 0.35, 0.4, 0.35), 0.2, 0.35, true);
        Try("box", 0x2F, false, () => Drag(0.05, 0.45, 0.4, 0.65), 0.2, 0.55, false);
        Check("box has a border", IsInk(0.2, 0.45), Describe(0.2, 0.45));
        Try("ellipse", 0x30, false, () => Drag(0.05, 0.7, 0.4, 0.95), 0.225, 0.7, true);
        Try("area brush", 0x22, false, () => Drag(0.6, 0.2, 0.9, 0.2), 0.75, 0.2, true);
        Try("ground circle", 0x22, true, () => Drag(0.85, 0.75, 0.95, 0.75), 0.947, 0.75, true);
        Check("a zone is see-through inside", IsTint(0.85, 0.75), Describe(0.85, 0.75));
        Check("a zone has a rim", IsInk(0.947, 0.75), Describe(0.947, 0.75));
        Try("ground path", 0x2F, true, () => Drag(0.8, 0.42, 0.95, 0.42), 0.87, 0.42, true);
        Try("numbered steps", 0x14, true, () => { Drag(0.6, 0.5, 0.6, 0.5); Drag(0.7, 0.5, 0.7, 0.5); marks++; }, 0.6, 0.465, true);

        PressWith(0x14, false);
        Drag(0.55, 0.7, 0.55, 0.7);
        Settle();
        Ui(() => // what Alt+F4 does
        {
            foreach (TextEditor box in Application.Current.Windows.OfType<TextEditor>())
                Native.PostMessage(new System.Windows.Interop.WindowInteropHelper(box).Handle, 0x10, 0, 0);
            return 0;
        });
        Check("closing the text box does not trap the user", Soon(() => _app.Session.TypingAt is null && !Application.Current.Windows.OfType<TextEditor>().Any()));
        Drag(0.55, 0.7, 0.55, 0.7);
        Settle();
        foreach (char c in "GANK") Press((ushort)Keyboard.ScanCode(c));
        Press(0x1C); // Enter
        Check("text works", Strokes() == marks + 1 && Ui(() => _app.Session.Document.Strokes[^1].Text) is { } typed && typed.Equals("gank", StringComparison.OrdinalIgnoreCase),
            $"{Strokes()} marks, typed \"{Ui(() => _app.Session.Document.Strokes[^1].Text)}\"");
        Check("typing hands the keyboard back", Soon(() => TargetInFront()));
        Check("typed letters stay out of the app underneath", TargetReport()[3] == 0, $"{TargetReport()[3]} letters");
        marks = Strokes();

        PressWith(0x13, false);
        Drag(0.2, 0.22, 0.2, 0.27); // short, so it only reaches the arrow
        Check("eraser works", Strokes() == marks - 1, $"{Strokes()} marks instead of {marks - 1}");
        Press(0x2C);
        Check("undo works", Strokes() == marks);
        if (_pictures is not null) Save("tools-on-frozen-screen", Whole);
        Press(EscScan);

        Press(DrawScan);
        PressWith(0x11, shift: true);
        Settle();
        Check("the whiteboard opens", Soon(() => _app.Session.Surface == Surface.Board && IsNearWhite(PixelAt(X(0.5), Y(-0.15)))));
        PressWith(0x30, shift: true);
        Settle();
        Check("the blackboard opens", Soon(() => PixelAt(X(0.5), Y(0.5)) >> 16 < 40), Describe(0.5, 0.5));
        Press(EscScan);
        Check("Esc closes the board", Ui(() => _app.Session.Surface) == Surface.Live && IsWhite(0.5, 0.5), Describe(0.5, 0.5));
        Ui(() => { _app.Tools.Select(Tool.Pen); return 0; });
    }

    // --- Pictures for the documentation

    private Int32Rect Whole => Ui(Screens.All)[0];

    private void TakePictures()
    {
        Ui(() =>
        {
            _app.Settings.GhostMode = false;
            _app.ApplySettings();
            _app.Session.SetDrawing(true, _app.Now);
            _toolbar.Pose(options: false);
            return 0;
        });
        Int32Rect m = Whole;
        MoveTo(m.X + 30, m.Y + m.Height - 30);
        Settle();
        SaveWindow("toolbar", _toolbar);
        Ui(() => { _app.Use(Tool.Arrow); _toolbar.Pose(options: true); return 0; });
        Settle();
        SaveWindow("toolbar-options", _toolbar);
        Ui(() => { _toolbar.Pose(options: false); _app.Session.SetDrawing(false, _app.Now); return 0; });
        foreach (DockEdge edge in Enum.GetValues<DockEdge>())
        {
            Ui(() => { _app.Settings.Dock = edge; _app.ApplySettings(); _toolbar.Pose(options: true); return 0; });
            Settle();
            Save($"toolbar-{edge.ToString().ToLowerInvariant()}", m);
        }
        Ui(() => { _toolbar.Pose(options: false); _app.Settings.Dock = DockEdge.Top; _app.ApplySettings(); return 0; });
        SettingsWindow window = Ui(() => { var w = new SettingsWindow(_app); w.Show(); return w; });
        foreach (int page in Enumerable.Range(0, 6))
        {
            Ui(() => { window.ShowPage(page); return 0; });
            Settle();
            Save($"settings-{page + 1}", m);
        }
        Ui(() => { _app.Keys.Open(welcome: true); return 0; });
        Settle();
        SaveWindow("keys", _app.Keys);
        Ui(() => { _app.Keys.Hide(); window.Close(); _app.Settings.GhostMode = true; _app.ApplySettings(); _app.Tools.Select(Tool.Pen); return 0; });
        Settle();
    }

    private void Save(string name, Int32Rect area) =>
        Pictures.SaveAsync(Ui(() => Screens.Capture(area)), _pictures!, name).Wait();

    // --- Reading results

    private void Check(string what, bool ok, string detail = "")
    {
        _passed &= ok;
        _report.Append(ok ? "  ok    " : "  FAIL  ").Append(what).Append(ok || detail == "" ? "" : $" ({detail})").Append('\n');
        SaveProgress();
    }

    private void Note(string text)
    {
        _report.Append(text).Append('\n');
        SaveProgress();
    }

    /// <summary>If the app hangs or crashes mid-check, this file shows how far it got.</summary>
    private void SaveProgress()
    {
        if (_pictures is not null) File.WriteAllText(Path.Combine(_pictures, "progress.txt"), _report.ToString());
    }

    private T Ui<T>(Func<T> read) => _toolbar.Dispatcher.Invoke(read);
    private int Strokes() => Ui(() => _app.Session.Document.Strokes.Count);
    private bool TargetInFront() => Native.GetForegroundWindow() == _targetWindow;
    private int Clicks => TargetReport()[1];
    private int Spaces => TargetReport()[2];
    private void MakeTargetBlue(bool blue) => Native.PostMessage(_targetWindow, CheckTarget.SetBackground, blue ? 1 : 0, 0);

    /// <summary>The numbers in the target's title. Place 0 is unused.</summary>
    private unsafe int[] TargetReport()
    {
        char* buffer = stackalloc char[128];
        int length = Native.GetWindowText(_targetWindow, buffer, 128);
        return [.. new string(buffer, 0, length).Split('|').Select((part, i) => i > 0 ? int.Parse(part) : 0)];
    }


    private int X(double part) => _area.X + (int)(_area.Width * part);
    private int Y(double part) => _area.Y + (int)(_area.Height * part);

    private static uint PixelAt(int x, int y)
    {
        nint dc = Native.GetDC(0);
        uint bgr = Native.GetPixel(dc, x, y);
        Native.ReleaseDC(0, dc);
        return (bgr & 0xFF) << 16 | bgr & 0xFF00 | bgr >> 16 & 0xFF;
    }

    private static bool IsInkAt(int x, int y)
    {
        uint c = PixelAt(x, y);
        return c >> 16 > 180 && (c >> 8 & 0xFF) < 130 && (c & 0xFF) < 130;
    }

    private bool IsInk(double x, double y) => IsInkAt(X(x), Y(y));
    private bool IsWhite(double x, double y) => IsNearWhite(PixelAt(X(x), Y(y)));
    private bool IsTint(double x, double y) => PixelAt(X(x), Y(y)) is var c && c >> 16 > 240 && (c >> 8 & 0xFF) is > 170 and < 235;
    // The live screen's mouse catcher takes 1 of 255 off.
    private static bool IsNearWhite(uint c) => c >> 16 > 250 && (c >> 8 & 0xFF) > 250 && (c & 0xFF) > 250;
    private string Describe(double x, double y) => $"#{PixelAt(X(x), Y(y)):X6}";

    /// <summary>Waits a while, so a slow computer is not mistaken for a broken one.</summary>
    private bool Soon(Func<bool> condition, int seconds = 2)
    {
        var timer = Stopwatch.StartNew();
        while (!Ui(condition))
        {
            if (timer.Elapsed.TotalSeconds > seconds) return false;
            Thread.Sleep(20);
        }
        return true;
    }

    // --- Acting like a person

    private static void Settle() => Thread.Sleep(250);

    private static void Key(ushort scan, bool up = false)
    {
        var input = new Native.INPUT { Type = Native.INPUT_KEYBOARD };
        input.Data.Key = new Native.KEYBDINPUT { Vk = (ushort)new KeyChoice(scan).VirtualKey(), Scan = scan, Flags = up ? Native.KEYEVENTF_KEYUP : 0 };
        Native.SendInput(1, input, Marshal.SizeOf<Native.INPUT>());
    }

    private static void Mouse(uint flags, int x = 0, int y = 0)
    {
        var input = new Native.INPUT { Type = Native.INPUT_MOUSE };
        input.Data.Mouse = new Native.MOUSEINPUT { X = x, Y = y, Flags = flags };
        Native.SendInput(1, input, Marshal.SizeOf<Native.INPUT>());
    }

    private static void MoveTo(int x, int y)
    {
        // Absolute positions run from 0 to 65535 across all monitors. Aim for the middle of the pixel.
        int left = Native.GetSystemMetrics(76), top = Native.GetSystemMetrics(77);
        int width = Native.GetSystemMetrics(78), height = Native.GetSystemMetrics(79);
        Mouse(Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK,
            (int)(((x - left) + 0.5) * 65536 / width), (int)(((y - top) + 0.5) * 65536 / height));
    }

    /// <summary>What the pointer looks like, as Windows names it.</summary>
    private static nint Pointer()
    {
        var info = new Native.CURSORINFO { Size = Marshal.SizeOf<Native.CURSORINFO>() };
        return Native.GetCursorInfo(ref info) ? info.Cursor : 0;
    }

    private static void PressWithControl(ushort scan)
    {
        Key(CtrlScan);
        Press(scan);
        Key(CtrlScan, up: true);
        Settle();
    }

    private static void PressWith(ushort scan, bool shift)
    {
        if (shift) Key(ShiftScan);
        Press(scan);
        if (shift) Key(ShiftScan, up: true);
        Settle();
    }

    private static void Press(ushort scan)
    {
        Key(scan);
        Thread.Sleep(60);
        Key(scan, up: true);
        Settle();
    }

    private static void PressFreeze()
    {
        Key(CtrlScan);
        Press(DrawScan);
        Key(CtrlScan, up: true);
        Settle();
    }

    /// <summary>The first freeze can be slow, so wait for it rather than for a fixed time.</summary>
    private void PressFreezeAndWait(bool frozen)
    {
        PressFreeze();
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 6 && Ui(() => _app.IsCapturing || _app.FrozenVisible != frozen)) Thread.Sleep(50);
        Settle();
    }

    private static void Hold(Action action)
    {
        Key(DrawScan);
        Thread.Sleep(120);
        action();
        Key(DrawScan, up: true);
        Settle();
    }

    private void Click(double x, double y)
    {
        MoveTo(X(x), Y(y));
        Thread.Sleep(60);
        Mouse(Native.MOUSEEVENTF_LEFTDOWN);
        Thread.Sleep(30);
        Mouse(Native.MOUSEEVENTF_LEFTUP);
        Settle();
    }

    private void Drag(double x1, double y1, double x2, double y2) => DragTo(X(x1), Y(y1), X(x2), Y(y2));

    private static void DragTo(int x1, int y1, int x2, int y2, uint down = Native.MOUSEEVENTF_LEFTDOWN, uint up = Native.MOUSEEVENTF_LEFTUP)
    {
        MoveTo(x1, y1);
        Thread.Sleep(40);
        Mouse(down);
        for (int i = 1; i <= 12; i++)
        {
            MoveTo(x1 + (x2 - x1) * i / 12, y1 + (y2 - y1) * i / 12);
            Thread.Sleep(8);
        }
        Mouse(up);
        Thread.Sleep(40);
    }
}
