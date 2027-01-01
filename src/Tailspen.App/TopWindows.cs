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

    /// <summary>"chrome" or "msedge" if it is a window of those, or null. Other programs, League above all, are never looked up.</summary>
    public unsafe string? Browser
    {
        get
        {
            char* text = stackalloc char[64];
            if (new string(text, 0, Native.GetClassName(Handle, text, 64)) != "Chrome_WidgetWin_1") return null; // everything built on Chromium
            return TopWindows.NameOf(Process) is ("chrome" or "msedge") and var name ? name : null;
        }
    }

    public unsafe string Title
    {
        get
        {
            char* text = stackalloc char[1024];
            return new string(text, 0, Native.GetWindowText(Handle, text, 1024));
        }
    }
}

/// <summary>Finds out what the user is looking at. Windows knows all of this, so no program is asked.</summary>
internal static class TopWindows
{
    private static readonly ConcurrentDictionary<int, string> Names = new();
    private static long _namesSince;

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
        [.. from w in All() where !w.Minimized let browser = w.Browser where browser is not null select new BrowserWindow(browser, w.Title)];

    /// <summary>The program a process runs, such as "chrome". Empty if it is gone.</summary>
    internal static string NameOf(int process)
    {
        // Finding a name is slow, but Windows gives the numbers of closed programs to new ones.
        if (Environment.TickCount64 - Interlocked.Read(ref _namesSince) > 5000)
        {
            Names.Clear();
            Interlocked.Exchange(ref _namesSince, Environment.TickCount64);
        }
        if (Names.TryGetValue(process, out string? known)) return known;
        try
        {
            using Process p = Process.GetProcessById(process);
            return Names[process] = p.ProcessName.ToLowerInvariant();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return ""; }
    }
}
