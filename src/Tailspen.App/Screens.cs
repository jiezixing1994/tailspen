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

    /// <summary>Windows' name for the monitor at a point. It stays the same when the monitor changes its size or place.</summary>
    public static string? NameAt(int x, int y) => NameOf(Native.MonitorFromPoint(new Native.POINT { X = x, Y = y }, 0));

    private static unsafe string? NameOf(nint monitor)
    {
        var info = new Native.MONITORINFOEX();
        info.Info.Size = sizeof(Native.MONITORINFOEX);
        if (monitor == 0 || !Native.GetMonitorInfo(monitor, ref info)) return null;
        string output = new(info.Device);
        // Windows may give the name of an unplugged monitor's output to another monitor, so the monitor itself belongs to it.
        var device = new Native.DISPLAY_DEVICE { Size = sizeof(Native.DISPLAY_DEVICE) };
        return Native.EnumDisplayDevices(output, 0, ref device, Native.EDD_GET_DEVICE_INTERFACE_NAME) ? $"{output} {new string(device.Id)}" : output;
    }

    /// <summary>The monitor with this name, or 0 if it is gone.</summary>
    public static nint Handle(string name)
    {
        nint found = 0;
        Native.EnumDisplayMonitors(0, 0, (nint monitor, nint _, ref Native.RECT _, nint _) =>
        {
            if (NameOf(monitor) == name) found = monitor;
            return found == 0;
        }, 0);
        return found;
    }

    public static (int X, int Y) Mouse => Native.GetCursorPos(out Native.POINT p) ? (p.X, p.Y) : (0, 0);

    /// <summary>The monitor that holds a point, or the first one.</summary>
    public static Int32Rect At(int x, int y)
    {
        IReadOnlyList<Int32Rect> all = All();
        foreach (Int32Rect m in all)
            if (x >= m.X && x < m.X + m.Width && y >= m.Y && y < m.Y + m.Height) return m;
        return all[0];
    }

    /// <summary>
    /// Windows can draw a thin yellow frame around a screen that is being recorded. It is not in the video, but a still
    /// would bring it in. This puts the pixels beside the frame in its place. A picture without the frame stays as it is.
    /// </summary>
    public static BitmapSource WithoutFrame(BitmapSource picture)
    {
        const int thickest = 16;
        (int w, int h) = (picture.PixelWidth, picture.PixelHeight);
        if (w < 100 || h < 100) return picture;
        var bgr = new FormatConvertedBitmap(picture, System.Windows.Media.PixelFormats.Bgr32, null, 0);
        var pixels = new uint[w * h];
        bgr.CopyPixels(pixels, w * 4, 0);

        int thick = 0;
        while (thick < thickest && IsFrame(thick, h / 2) && IsFrame(w - 1 - thick, h / 2) && IsFrame(w / 2, thick) && IsFrame(w / 2, h - 1 - thick)) thick++;
        if (thick == 0) return picture;
        thick++; // its inner side is a darker line
        for (int y = 0; y < h; y++)
        {
            bool side = y >= thick && y < h - thick;
            int fromY = Math.Clamp(y, thick, h - 1 - thick);
            for (int x = 0; x < w; x++)
            {
                if (side && x == thick) x = w - thick;
                pixels[y * w + x] = pixels[fromY * w + Math.Clamp(x, thick, w - 1 - thick)];
            }
        }
        BitmapSource clean = BitmapSource.Create(w, h, picture.DpiX, picture.DpiY, System.Windows.Media.PixelFormats.Bgr32, null, pixels, w * 4);
        clean.Freeze();
        return clean;

        bool IsFrame(int x, int y)
        {
            uint c = pixels[y * w + x];
            return (c >> 16 & 0xFF) > 180 && (c >> 8 & 0xFF) > 150 && (c & 0xFF) < 100; // a little see-through: 197, 167, 4 on black
        }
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
