using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Tailspen.App;

/// <summary>
/// Stands in for the video player during the self-check. It runs as a second process, because Windows
/// applies its rules about who may take the keyboard only between programs. It reports through its window
/// title: clicks, spaces, other keys, and its area in physical pixels.
/// </summary>
internal static class CheckTarget
{
    public const string Argument = "--check-target";
    public const int SetBackground = 0x8001; // WM_APP + 1; 1 is blue, 0 is white
    public const string Name = "tailspen self-check";

    /// <param name="owner">The process running the check. The window goes away with it.</param>
    public static int Run(int owner)
    {
        int clicks = 0, spaces = 0, others = 0;
        var window = new Window
        {
            Title = Name, Width = 900, Height = 600, Background = Brushes.White, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, WindowStyle = WindowStyle.ToolWindow,
        };
        window.MouseLeftButtonDown += (_, _) => { clicks++; Report(); };
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Space) spaces++;
            else if (e.Key is >= Key.A and <= Key.Z) others++;
            Report();
        };
        window.Loaded += (_, _) =>
        {
            HwndSource.FromHwnd(new WindowInteropHelper(window).Handle).AddHook((nint _, int message, nint value, nint _, ref bool _) =>
            {
                if (message == SetBackground) window.Background = value == 1 ? Brushes.Blue : Brushes.White;
                return 0;
            });
            Report();
        };
        var app = new Application();
        new Thread(() =>
        {
            try { Process.GetProcessById(owner).WaitForExit(); }
            catch (ArgumentException) { } // already gone
            Environment.Exit(0);
        }) { IsBackground = true }.Start();
        return app.Run(window);

        void Report()
        {
            Point a = window.PointToScreen(new(150, 120)), b = window.PointToScreen(new(750, 420));
            window.Title = $"{Name}|{clicks}|{spaces}|{others}|{(int)a.X}|{(int)a.Y}|{(int)(b.X - a.X)}|{(int)(b.Y - a.Y)}";
        }
    }
}
