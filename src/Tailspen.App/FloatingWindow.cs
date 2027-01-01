using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Tailspen.App;

/// <summary>A small transparent window above the ink that never takes keyboard focus.</summary>
internal abstract class FloatingWindow : Window
{
    private readonly bool _clickThrough;
    private readonly bool _hiddenFromStudents;

    /// <param name="clickThrough">The mouse passes through it.</param>
    /// <param name="hiddenFromStudents">Seen by the user but left out of shared screens, recordings and captures.</param>
    protected FloatingWindow(bool clickThrough, bool hiddenFromStudents)
    {
        _clickThrough = clickThrough;
        _hiddenFromStudents = hiddenFromStudents;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = Theme.Font;
        UseLayoutRounding = true;
    }

    protected nint Handle { get; private set; }
    protected double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Handle = new WindowInteropHelper(this).Handle;
        nint style = Native.GetWindowLongPtr(Handle, Native.GWL_EXSTYLE) | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
        if (_clickThrough) style |= Native.WS_EX_TRANSPARENT;
        Native.SetWindowLongPtr(Handle, Native.GWL_EXSTYLE, style);
        // On Windows older than 10 2004 this fails and the window is simply visible to everyone.
        if (_hiddenFromStudents) Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE);
        HwndSource.FromHwnd(Handle).AddHook((nint _, int message, nint _, nint _, ref bool handled) =>
        {
            if (message != Native.WM_MOUSEACTIVATE) return 0;
            handled = true;
            return Native.MA_NOACTIVATE;
        });
    }

    /// <summary>Moves the top left corner, in physical screen pixels.</summary>
    protected void MoveTo(int x, int y) =>
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

    /// <summary>Puts it above windows that opened later, such as a frozen screen.</summary>
    public void Raise()
    {
        if (Handle != 0 && IsVisible)
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOACTIVATE);
    }

    /// <summary>What it looks like. Windows leaves windows hidden from students out of every copy of the screen.</summary>
    internal System.Windows.Media.Imaging.BitmapSource Picture()
    {
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(ActualWidth * 2), (int)(ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        picture.Render((Visual)Content);
        return Theme.Frozen(picture);
    }

    public void SetCloaked(bool cloaked)
    {
        if (Handle != 0) Native.DwmSetWindowAttribute(Handle, Native.DWMWA_CLOAK, cloaked ? 1 : 0, sizeof(int));
    }
}
