using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Tailspen.Core;

namespace Tailspen.App;

internal static class Screens
{
    /// <summary>Every monitor's area in physical pixels. Relies on the per-monitor DPI setting in app.manifest.</summary>
    public static IReadOnlyList<Int32Rect> All()
    {
        var found = new List<Int32Rect>();
        Native.EnumDisplayMonitors(0, 0, (nint _, nint _, ref Native.RECT r, nint _) =>
        {
            found.Add(new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            return true;
        }, 0);
        return found;
    }

    /// <summary>The part of a monitor that the Windows taskbar leaves free.</summary>
    public static Area Free(Int32Rect monitor)
    {
        var info = new Native.MONITORINFO { Size = Marshal.SizeOf<Native.MONITORINFO>() };
        nint handle = Native.MonitorFromPoint(new Native.POINT { X = monitor.X + monitor.Width / 2, Y = monitor.Y + monitor.Height / 2 }, 2);
        if (!Native.GetMonitorInfo(handle, ref info)) return new(monitor.X, monitor.Y, monitor.Width, monitor.Height);
        Native.RECT r = info.Work;
        return new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    /// <summary>True if the mouse can cross this side of a monitor onto another one.</summary>
    public static bool HasNeighbor(Int32Rect m, DockEdge side) => All().Any(o => o != m && (side switch
    {
        DockEdge.Left => o.X + o.Width == m.X, DockEdge.Right => o.X == m.X + m.Width, _ => o.X < m.X + m.Width && o.X + o.Width > m.X,
    }) && (side switch
    {
        DockEdge.Top => o.Y + o.Height == m.Y, DockEdge.Bottom => o.Y == m.Y + m.Height, _ => o.Y < m.Y + m.Height && o.Y + o.Height > m.Y,
    }));

    public static (int X, int Y) Mouse => Native.GetCursorPos(out Native.POINT p) ? (p.X, p.Y) : (0, 0);

    /// <summary>The monitor that holds a point, or the first one.</summary>
    public static Int32Rect At(int x, int y)
    {
        IReadOnlyList<Int32Rect> all = All();
        foreach (Int32Rect m in all)
            if (x >= m.X && x < m.X + m.Width && y >= m.Y && y < m.Y + m.Height) return m;
        return all[0];
    }

    /// <summary>Copies what is on screen, without the mouse pointer. Protected video comes out black.</summary>
    public static BitmapSource Capture(Int32Rect area)
    {
        nint screen = Native.GetDC(0);
        nint memory = Native.CreateCompatibleDC(screen);
        nint bitmap = Native.CreateCompatibleBitmap(screen, area.Width, area.Height);
        nint previous = Native.SelectObject(memory, bitmap);
        try
        {
            if (!Native.BitBlt(memory, 0, 0, area.Width, area.Height, screen, area.X, area.Y, Native.SRCCOPY))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not copy the screen.");
            Native.SelectObject(memory, previous);
            BitmapSource image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            Native.SelectObject(memory, previous);
            Native.DeleteObject(bitmap);
            Native.DeleteDC(memory);
            Native.ReleaseDC(0, screen);
        }
    }
}
