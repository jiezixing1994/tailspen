using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// Proves tailspen works on this computer by using it like a person would: real key and mouse events in,
/// real screen pixels out. The build server runs it on every change, and the user can run it from the tray.
/// </summary>
internal sealed class SelfCheck
{
    private const ushort DrawScan = 0x29, CtrlScan = 0x1D, EscScan = 0x01, SpaceScan = 0x39, ClearScan = 0x2E;
    private const double GoalMs = 30;

    private readonly Controller _app;
    private readonly StringBuilder _report = new();
    private readonly Window _target;   // stands in for the video player
    private Int32Rect _area;           // the target's middle, in physical pixels
    private int _clicks, _spaces;
    private bool _passed = true;

    private SelfCheck(Controller app)
    {
        _app = app;
        _target = new Window
        {
            Title = "tailspen self-check", Width = 900, Height = 600, Background = Brushes.White,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, WindowStyle = WindowStyle.ToolWindow, Topmost = false,
        };
        _target.MouseLeftButtonDown += (_, _) => _clicks++;
        _target.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Space) _spaces++; };
    }

    /// <summary>Call on the interface thread. The checks run on another one, so the interface stays live.</summary>
    public static async Task<(bool Passed, string Report)> RunAsync(Controller app)
    {
        var check = new SelfCheck(app);
        check._target.Show();
        await Task.Delay(700);
        Point a = check._target.PointToScreen(new(150, 120)), b = check._target.PointToScreen(new(750, 420));
        check._area = new Int32Rect((int)a.X, (int)a.Y, (int)(b.X - a.X), (int)(b.Y - a.Y));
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
            Mouse(Native.MOUSEEVENTF_LEFTUP);
            app.Session.EnvironmentChanged(app.Now);
            check._target.Close();
        }
        check._report.Insert(0, check._passed ? "ALL CHECKS PASSED\n\n" : "SOME CHECKS FAILED\n\n");
        return (check._passed, check._report.ToString());
    }

    private void Run()
    {
        Note($"tailspen {typeof(SelfCheck).Assembly.GetName().Version}, {RuntimeInformation.OSDescription}, {DateTime.Now:yyyy-MM-dd HH:mm}");
        Note($"Monitors: {string.Join("; ", Ui(Screens.All).Select(m => $"{m.Width}x{m.Height} at {m.X},{m.Y}"))}");
        Note($"Graphics tier: {RenderCapability.Tier >> 16} (2 means full hardware drawing)");
        Note("");
        Check("no other app owns our keys", _app.ConflictingKeys.Count == 0, string.Join(", ", _app.ConflictingKeys));

        // Pointer mode
        Click(0.5, 0.9);
        Check("clicks reach the app underneath", Ui(() => _clicks) == 1);
        Check("the app underneath has the keyboard", TargetInFront());

        // Hold to draw
        int clicks = Ui(() => _clicks);
        Hold(() => Drag(0.1, 0.2, 0.9, 0.2));
        Check("holding the key draws", Strokes() == 1 && IsInk(0.5, 0.2), $"{Strokes()} marks, middle pixel {Describe(0.5, 0.2)}");
        Check("drawing does not click the app underneath", Ui(() => _clicks) == clicks);
        Check("releasing the key stops drawing", !Ui(() => _app.Session.IsDrawing));
        Check("drawing does not take the keyboard", TargetInFront());
        Press(SpaceScan);
        Check("Space still reaches the app after drawing", Ui(() => _spaces) == 1);
        Click(0.5, 0.2);
        Check("clicks go through ink", Ui(() => _clicks) == clicks + 1);
        Thread.Sleep(3300);
        Check("ink fades by itself", Strokes() == 0 && IsWhite(0.5, 0.2), Describe(0.5, 0.2));

        // Tap to keep drawing on
        Press(DrawScan);
        bool on = Ui(() => _app.Session.Mode == InputMode.Latched);
        Press(EscScan);
        Check("tapping turns drawing on and Esc turns it off", on && !Ui(() => _app.Session.IsDrawing));

        // Freeze
        Hold(() => Drag(0.1, 0.4, 0.9, 0.4));
        PressFreeze();
        Check("the screen freezes", Ui(() => _app.Session.Surface) == Surface.Frozen);
        Check("live ink moves onto the frozen screen", Strokes() == 1 && IsInk(0.5, 0.4), Describe(0.5, 0.4));
        Press(ClearScan);
        Check("ink was not baked into the picture", IsWhite(0.5, 0.4), Describe(0.5, 0.4));
        Ui(() => _target.Background = Brushes.Blue);
        Settle();
        Check("the frozen picture hides changes behind it", IsWhite(0.5, 0.7), Describe(0.5, 0.7));
        Drag(0.1, 0.6, 0.9, 0.6);
        Thread.Sleep(3300);
        Check("ink on a frozen screen stays", Strokes() == 1 && IsInk(0.5, 0.6), Describe(0.5, 0.6));
        Check("a frozen screen does not take the keyboard", TargetInFront());
        Press(EscScan);
        Settle();
        Check("Esc returns to the live screen", !Ui(() => _app.Session.IsDrawing) && !IsWhite(0.5, 0.7) && !IsInk(0.5, 0.6), Describe(0.5, 0.7));
        PressFreeze();
        PressFreeze();
        Check("the freeze key also unfreezes", Ui(() => _app.Session.Surface) == Surface.Live);
        Ui(() => _target.Background = Brushes.White);
        Settle();

        // Every monitor
        foreach (Int32Rect m in Ui(Screens.All))
        {
            (int x, int y) = (m.X + m.Width / 2, m.Y + m.Height / 2);
            Hold(() => DragTo(x - 60, y, x + 60, y));
            Check($"ink lands correctly on the {m.Width}x{m.Height} monitor", IsInkAt(x, y), $"#{PixelAt(x, y):X6}");
            Thread.Sleep(3300);
        }

        // Speed
        Press(DrawScan);
        Speed("one long mark", []);
        Speed("one long mark while ten others fade", [.. Enumerable.Range(0, 10).Select(i => 0.05 + i * 0.05)]);
        Press(EscScan);
    }

    /// <summary>
    /// Time from a mouse movement until ink is on screen at that spot. Reading the screen can itself wait
    /// for a frame, so this errs on the slow side. It does not include the monitor's own delay.
    /// </summary>
    private void Speed(string name, double[] others)
    {
        foreach (double y in others) Drag(0.1, y, 0.9, y);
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
            else missed++;
        }
        Mouse(Native.MOUSEEVENTF_LEFTUP);
        times.Sort();
        if (times.Count == 0)
        {
            Check($"speed, {name}", false, "ink never appeared");
            return;
        }
        double p95 = times[(int)(times.Count * 0.95)];
        Check($"speed, {name}: ink always appears", missed == 0, $"{missed} of {steps} missing");
        // Reported, not a pass or fail: the build server has no graphics card. The goal is for the user's PC.
        Note($"  SPEED {name}: half within {times[times.Count / 2]:F0} ms, 95% within {p95:F0} ms. Goal {GoalMs} ms: {(p95 <= GoalMs ? "met" : "NOT met")}");
        Thread.Sleep(3300);
    }

    // --- Reading results

    private void Check(string what, bool ok, string detail = "")
    {
        _passed &= ok;
        _report.Append(ok ? "  ok    " : "  FAIL  ").Append(what).Append(ok || detail == "" ? "" : $" ({detail})").Append('\n');
    }

    private void Note(string text) => _report.Append(text).Append('\n');
    private T Ui<T>(Func<T> read) => _target.Dispatcher.Invoke(read);
    private int Strokes() => Ui(() => _app.Session.Document.Strokes.Count);
    private bool TargetInFront() => Ui(() => Native.GetForegroundWindow() == new WindowInteropHelper(_target).Handle);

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
    private bool IsWhite(double x, double y) => PixelAt(X(x), Y(y)) == 0xFFFFFF;
    private string Describe(double x, double y) => $"#{PixelAt(X(x), Y(y)):X6}";

    // --- Acting like a person

    private static void Settle() => Thread.Sleep(250);

    private static void Key(ushort scan, bool up = false)
    {
        var input = new Native.INPUT { Type = Native.INPUT_KEYBOARD };
        input.Data.Key = new Native.KEYBDINPUT { Scan = scan, Flags = Native.KEYEVENTF_SCANCODE | (up ? Native.KEYEVENTF_KEYUP : 0) };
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
        Thread.Sleep(700);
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

    private static void DragTo(int x1, int y1, int x2, int y2)
    {
        MoveTo(x1, y1);
        Thread.Sleep(40);
        Mouse(Native.MOUSEEVENTF_LEFTDOWN);
        for (int i = 1; i <= 12; i++)
        {
            MoveTo(x1 + (x2 - x1) * i / 12, y1 + (y2 - y1) * i / 12);
            Thread.Sleep(8);
        }
        Mouse(Native.MOUSEEVENTF_LEFTUP);
        Thread.Sleep(40);
    }
}
