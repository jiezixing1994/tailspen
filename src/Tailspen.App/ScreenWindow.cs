using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// Covers one monitor: a transparent sheet over the live screen, or a solid frozen picture or board. It never takes keyboard focus, so the video player keeps it.
/// </summary>
internal sealed class ScreenWindow : Window
{
    private readonly Int32Rect _monitor;
    private nint _handle;

    public static ScreenWindow Live(Int32Rect monitor) => new(monitor, InkLayer.MouseCatcher, null, solid: false);
    public static ScreenWindow Still(Int32Rect monitor, BitmapSource picture) => new(monitor, Brushes.Black, picture, solid: true);
    public static ScreenWindow Board(Int32Rect monitor, BoardColor color) =>
        new(monitor, Theme.Ink(color == BoardColor.White ? 0xFFFFFFu : 0x101214u), null, solid: true);

    private ScreenWindow(Int32Rect monitor, Brush fill, BitmapSource? picture, bool solid)
    {
        _monitor = monitor;
        Ink = new InkLayer(monitor, fill, picture);
        Content = Ink;
        Title = "tailspen";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = !solid;
        Background = solid ? Brushes.Black : Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        UseLayoutRounding = true;
        Cursor = Cursors.Cross;
        WindowStartupLocation = WindowStartupLocation.Manual;
    }

    public InkLayer Ink { get; }
    public Int32Rect Monitor => _monitor;

    public event Action<InkPoint>? Pressed;
    /// <summary>The mouse moved, with or without its button down.</summary>
    public event Action<InkPoint>? Moved;
    public event Action<InkPoint>? Released;
    public event Action? MouseGone;
    public event Action<int>? Wheel;
    /// <summary>Windows took the mouse away mid-mark, for example for a security prompt.</summary>
    public event Action? Interrupted;

    /// <summary>Shows the window without letting it appear on screen yet, so a half-drawn frame is never seen.</summary>
    public void ShowCloaked(bool cloaked)
    {
        _handle = new WindowInteropHelper(this).EnsureHandle();
        SetCloaked(cloaked);
        Place();
        Show();
        Place();
    }

    /// <summary>Puts it above every other window, including other always-on-top ones.</summary>
    public void Raise() =>
        Native.SetWindowPos(_handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOACTIVATE);

    public void SetCloaked(bool cloaked) => Native.DwmSetWindowAttribute(_handle, Native.DWMWA_CLOAK, cloaked ? 1 : 0, sizeof(int));

    /// <summary>Live screen only: decides whether the mouse draws or goes to the app underneath.</summary>
    public void SetDrawing(bool drawing)
    {
        nint style = Native.GetWindowLongPtr(_handle, Native.GWL_EXSTYLE);
        nint wanted = drawing ? style & ~Native.WS_EX_TRANSPARENT : style | Native.WS_EX_TRANSPARENT;
        if (wanted != style) Native.SetWindowLongPtr(_handle, Native.GWL_EXSTYLE, wanted);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint handle = new WindowInteropHelper(this).Handle;
        nint style = Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(handle, Native.GWL_EXSTYLE, style | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
        HwndSource.FromHwnd(handle).AddHook((nint _, int message, nint _, nint _, ref bool handled) =>
        {
            if (message != Native.WM_MOUSEACTIVATE) return 0;
            handled = true;
            return Native.MA_NOACTIVATE;
        });
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        // Windows resizes the window when it lands on a monitor with other scaling. Put it back afterwards.
        Dispatcher.BeginInvoke(Place);
    }

    private void Place()
    {
        Native.SetWindowPos(_handle, Native.HWND_TOPMOST, _monitor.X, _monitor.Y, _monitor.Width, _monitor.Height, Native.SWP_NOACTIVATE);
        Ink.SetScale(VisualTreeHelper.GetDpi(this).DpiScaleX);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse(); // keeps the mark going when it crosses to another monitor
        Pressed?.Invoke(Position(e));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Moved?.Invoke(Position(e));
    }

    protected override void OnMouseLeave(MouseEventArgs e) => MouseGone?.Invoke();
    protected override void OnMouseWheel(MouseWheelEventArgs e) => Wheel?.Invoke(Math.Sign(e.Delta));

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        Released?.Invoke(Position(e));
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => Interrupted?.Invoke();

    private InkPoint Position(MouseEventArgs e) => Ink.ToScreen(e.GetPosition(Ink));
}
