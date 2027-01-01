using System.Diagnostics;
using System.IO;
using System.Windows;
using Tailspen.Core;
using Tailspen.Core.Recording;
using Forms = System.Windows.Forms;

namespace Tailspen.App;

internal static class Program
{
    /// <summary>
    /// Runs in the tray. "--self-check FILE" runs the self-check without asking, writes the report to FILE
    /// and exits with 0 if everything passed. Add a folder to also save pictures of the app there.
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Closing after an error: " + e.ExceptionObject);
        try
        {
            return Run(args);
        }
        catch (Exception e)
        {
            Log.Write("Could not run: " + e);
            // Our windows can cover every monitor. Take them away first, or the message would be out of reach behind them.
            if (Application.Current is { } app)
                foreach (Window w in app.Windows) w.Hide();
            Watchdog.Stop(); // only now: hiding a window can hang too, and then it has to end us
            MessageBox.Show($"tailspen has to close because of an error:\n\n{e.Message}\n\nDetails are in {Log.Folder}", "tailspen",
                MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, MessageBoxOptions.DefaultDesktopOnly); // shown above everything
            return 3;
        }
    }

    private static int Run(string[] args)
    {
        if (args.Length > 1 && args[0] == CheckTarget.Argument) return CheckTarget.Run(int.Parse(args[1]));

        using var single = new Mutex(true, @"Local\tailspen", out bool first);
        bool checking = args.Length > 1 && args[0] == "--self-check";
        using var summons = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\tailspen-show");
        if (!first)
        {
            if (!checking) summons.Set(); // the one that runs shows its toolbar
            return 2;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Theme.Load(app);

        var file = new SettingsFile(Path.Combine(Log.Folder, "settings.json"));
        string? damaged = null;
        Settings settings = checking ? new Settings() : file.Load(out damaged);
        if (damaged is not null) Log.Write("Settings could not be read: " + damaged);

        using var controller = new Controller(file, settings, temporarySettings: checking);
        if (settings.StartWithWindows) Autostart.Set(true); // the program may have been moved since
        SettingsWindow? settingsWindow = null;
        var toolbar = new Toolbar(controller, OpenSettings);
        using var tray = new Forms.NotifyIcon { Icon = MakeIcon(), Text = "tailspen", Visible = true };
        void Tell(string message) => tray.ShowBalloonTip(8000, "tailspen", message, Forms.ToolTipIcon.Info);
        controller.Problem += Tell;

        RegisteredWaitHandle listening = ThreadPool.RegisterWaitForSingleObject(summons, (_, _) => app.Dispatcher.BeginInvoke(toolbar.Summon), null, Timeout.Infinite, executeOnlyOnce: false);
        app.Exit += (_, _) => listening.Unregister(null);
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) toolbar.Summon(); };

        app.Startup += async (_, _) =>
        {
            Watchdog.Start(app.Dispatcher);
            if (checking)
            {
                (bool passed, string report) = await SelfCheck.RunAsync(controller, toolbar, args.ElementAtOrDefault(2));
                File.WriteAllText(args[1], report);
                app.Shutdown(passed ? 0 : 1);
            }
            else if (file.IsLocked) Tell("Your settings are in use by another program, so tailspen started with the usual ones. Changes made now are not kept.");
            else if (damaged is not null) Tell("Your settings could not be read, so tailspen started fresh. The old file is kept beside the new one.");
            else if (controller.ConflictingKeys.Count > 0)
                Tell("Another app already uses: " + string.Join(", ", controller.ConflictingKeys.Select(c => settings.Keys[c].Name())) + ". You can change keys in Settings.");
            if (checking) return;
            if (!settings.KeysShown)
            {
                controller.Keys.Open(welcome: true);
                settings.KeysShown = true;
                controller.ApplySettings();
            }
            var found = await Task.Run(() => new[] { settings.LessonFolder, settings.LastLessonFolder }.OfType<string>().Distinct().Select(f => LessonFiles.Rescue(f, Log.Write)).ToList());
            List<string> rescued = [.. found.SelectMany(f => f.Saved)], broken = [.. found.SelectMany(f => f.Damaged)];
            if (broken.Count > 0) Tell($"A recorded lesson that was cut off is damaged and may not play. It was kept: {Path.GetFileName(broken[0])}{(broken.Count > 1 ? $" and {broken.Count - 1} more" : "")}");
            else if (rescued.Count > 0) Tell($"A recorded lesson that was cut off has been saved: {Path.GetFileName(rescued[0])}{(rescued.Count > 1 ? $" and {rescued.Count - 1} more" : "")}");
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Freeze or unfreeze", null, (_, _) => controller.Run(Command.Freeze));
        menu.Items.Add("Record a lesson", null, (_, _) => controller.Lessons.Toggle());
        menu.Items.Add("Show or hide the toolbar", null, (_, _) => controller.Run(Command.GhostMode));
        menu.Items.Add("Keys", null, (_, _) => controller.Keys.Open(welcome: false));
        menu.Items.Add("Settings", null, (_, _) => OpenSettings());
        menu.Items.Add("Run self-check...", null, async (_, _) => await CheckFromMenu(controller, toolbar));
        menu.Items.Add("Quit", null, (_, _) =>
        {
            if (controller.Lessons.IsRecording && MessageBox.Show("A lesson is being recorded. End it, save it and quit?", "tailspen", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            IReadOnlyList<string> lost = controller.PrepareToQuit();
            if (lost.Count > 0) MessageBox.Show(string.Join("\n", lost), "tailspen");
            app.Shutdown();
        });
        app.SessionEnding += (_, _) => controller.PrepareToQuit();
        tray.ContextMenuStrip = menu;

        return app.Run();

        void OpenSettings()
        {
            controller.BackToLive();
            if (settingsWindow is null)
            {
                settingsWindow = new SettingsWindow(controller);
                settingsWindow.Closed += (_, _) => settingsWindow = null;
                settingsWindow.Show();
            }
            settingsWindow.Activate();
        }
    }

    private static async Task CheckFromMenu(Controller controller, Toolbar toolbar)
    {
        if (controller.Lessons.IsRecording)
        {
            MessageBox.Show("A lesson is being recorded. Stop it first.", "tailspen");
            return;
        }
        if (MessageBox.Show("The self-check moves your mouse for about a minute. Please don't touch the mouse or keyboard until the report opens. It also replaces what you last copied.\n\nStart now?",
                "tailspen", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        controller.Lessons.CloseChoices();
        (_, string report) = await SelfCheck.RunAsync(controller, toolbar, null);
        Directory.CreateDirectory(Log.Folder);
        string path = Path.Combine(Log.Folder, "self-check.txt");
        File.WriteAllText(path, report);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static System.Drawing.Icon MakeIcon()
    {
        using var image = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(image))
        using (var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(143, 184, 201), 6)
               { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.DrawBezier(pen, 4, 24, 12, 0, 18, 34, 28, 7);
        }
        return System.Drawing.Icon.FromHandle(image.GetHicon());
    }
}
