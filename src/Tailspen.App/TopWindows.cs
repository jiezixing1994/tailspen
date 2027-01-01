using System.Collections.Concurrent;
using System.Diagnostics;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>A window on screen, other than ours.</summary>
internal readonly record struct TopWindow(nint Handle, int Process, Native.RECT Rect, bool Minimized)
{
    public Area Area => new(Rect.Left, Rect.Top, Rect.Right - Rect.Left, Rect.Bottom - Rect.Top);
    public (int X, int Y) Middle => ((Rect.Left + Rect.Right) / 2, (Rect.Top + Rect.Bottom) / 2);
    public bool Holds((int X, int Y) p) => !Minimized && p.X >= Rect.Left && p.X < Rect.Right && p.Y >= Rect.Top && p.Y < Rect.Bottom;

    public unsafe string Title
    {
        get
        {
            char* text = stackalloc char[1024];
            return new string(text, 0, Native.GetWindowText(Handle, text, 1024));
        }
    }
}

/// <summary>Finds out what the user is looking at. No other program is opened or asked; Windows knows all of this.</summary>
internal static class TopWindows
{
    private static readonly ConcurrentDictionary<int, string> Names = new();

    /// <summary>From front to back. Leaves out small ones, hidden ones, and overlays that let clicks through and hide nothing.</summary>
    public static List<TopWindow> All()
    {
        var all = new List<TopWindow>();
        Native.EnumWindows((window, _) =>
        {
            if (!Native.IsWindowVisible(window)) return true;
            Native.GetWindowThreadProcessId(window, out uint process);
            if (process == Environment.ProcessId) return true;
            bool minimized = Native.IsIconic(window);
            if (!Native.GetWindowRect(window, out Native.RECT r) || !minimized && (r.Right - r.Left < 200 || r.Bottom - r.Top < 200)) return true;
            bool seeThrough = (Native.GetWindowLongPtr(window, Native.GWL_EXSTYLE) & Native.WS_EX_TRANSPARENT) != 0;
            bool hidden = Native.DwmGetWindowAttribute(window, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
            if (!seeThrough && !hidden) all.Add(new(window, (int)process, r, minimized));
            return true;
        }, 0);
        return all;
    }

    public static IReadOnlyList<BrowserWindow> Browsers() =>
        [.. All().Where(w => !w.Minimized).Select(w => (Window: w, Name: NameOf(w.Process))).Where(w => w.Name is "chrome" or "msedge").Select(w => new BrowserWindow(w.Name, w.Window.Title))];

    public static string NameOf(int process)
    {
        if (Names.Count > 500) Names.Clear(); // Windows uses numbers again
        return Names.GetOrAdd(process, id =>
        {
            try
            {
                using Process p = Process.GetProcessById(id);
                return p.ProcessName.ToLowerInvariant();
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return ""; }
        });
    }
}
