using System.Diagnostics;
using System.IO;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Tailspen.App;

internal static class Program
{
    /// <summary>
    /// Runs in the tray. "--self-check FILE" runs the self-check without asking, writes the report to FILE
    /// and exits with 0 if everything passed.
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        using var single = new Mutex(true, @"Local\tailspen", out bool first);
        if (!first)
        {
            MessageBox.Show("tailspen is already running. Look for its icon near the clock.", "tailspen");
            return 2;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => Log.Write("Closing after an error: " + e.Exception);

        using var controller = new Controller();
        using var tray = new Forms.NotifyIcon { Icon = MakeIcon(), Text = "tailspen", Visible = true };
        void Tell(string message) => tray.ShowBalloonTip(8000, "tailspen", message, Forms.ToolTipIcon.Info);
        controller.Problem += Tell;

        string? reportPath = args is ["--self-check", var path] ? path : null;
        app.Startup += async (_, _) =>
        {
            Watchdog.Start(app.Dispatcher);
            if (reportPath is not null)
            {
                (bool passed, string report) = await SelfCheck.RunAsync(controller);
                File.WriteAllText(reportPath, report);
                app.Shutdown(passed ? 0 : 1);
            }
            else if (controller.ConflictingKeys.Count > 0)
                Tell("Another app already uses: " + string.Join(", ", controller.ConflictingKeys));
            else
                Tell($"Hold {Controller.DrawKey} to draw. Press {Controller.FreezeKey} to freeze the screen.");
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add($"Freeze or unfreeze ({Controller.FreezeKey})", null, (_, _) => controller.ToggleFreeze());
        menu.Items.Add("Run self-check...", null, async (_, _) => await CheckFromMenu(controller));
        menu.Items.Add("Quit", null, (_, _) => app.Shutdown());
        tray.ContextMenuStrip = menu;

        return app.Run();
    }

    private static async Task CheckFromMenu(Controller controller)
    {
        if (MessageBox.Show("The self-check moves your mouse for about 30 seconds. Please don't touch the mouse or keyboard until the report opens.\n\nStart now?",
                "tailspen", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        (_, string report) = await SelfCheck.RunAsync(controller);
        Directory.CreateDirectory(Log.Folder);
        string path = Path.Combine(Log.Folder, "self-check.txt");
        File.WriteAllText(path, report);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static System.Drawing.Icon MakeIcon()
    {
        using var image = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(image))
        using (var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(255, 59, 48), 6)
               { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.DrawBezier(pen, 4, 24, 12, 0, 18, 34, 28, 7);
        }
        return System.Drawing.Icon.FromHandle(image.GetHicon());
    }
}
