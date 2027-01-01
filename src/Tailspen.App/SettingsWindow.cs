using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>Everything that can be set. Changes take effect at once, so there is no save button.</summary>
internal sealed class SettingsWindow : Window
{
    private readonly Controller _app;
    private readonly StackPanel _page = new() { Margin = new Thickness(28, 20, 28, 28), MaxWidth = 560 };
    private readonly Dictionary<Command, Button> _keys = [];
    private readonly TextBlock _keyMessage = Theme.Text("", 12, "Warning");
    private Command? _listening;

    public SettingsWindow(Controller app)
    {
        _app = app;
        Title = "tailspen settings";
        Width = 640;
        Height = 760;
        MinWidth = 520;
        MinHeight = 400;
        Background = Theme.Brush("Page");
        FontFamily = Theme.Font;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        Content = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => StopListening();
        Closed += (_, _) => { StopListening(); _app.Refreshed -= OnRefreshed; };
        _app.Refreshed += OnRefreshed;
        Build();
    }

    private CheckBox? _vertical;
    private Settings S => _app.Settings;

    /// <summary>The toolbar can also be turned by dragging it while this window is open.</summary>
    private void OnRefreshed()
    {
        ShowClocks();
        if (_vertical is not null) _vertical.IsChecked = S.IsDockUpright;
    }

    private void TurnToolbar(bool upright)
    {
        InkPoint? middle = null;
        if (S is { DockX: { } x, DockY: { } y })
        {
            Int32Rect m = Screens.At((int)x, (int)y);
            middle = new(m.X + m.Width / 2.0, m.Y + m.Height / 2.0);
        }
        S.TurnDock(upright, middle);
    }

    private void Build()
    {
        _page.Children.Clear();
        _keys.Clear();
        _page.Children.Add(Theme.Text("Settings", 24, strong: true));

        Section("General");
        Switch("Start with Windows", S.StartWithWindows, on => { S.StartWithWindows = on; Autostart.Set(on); });
        Switch("Mouse wheel changes size while drawing", S.WheelChangesSize, on => S.WheelChangesSize = on);
        Switch("Show a short note by the cursor", S.ShowHints, on => S.ShowHints = on);
        _vertical = Switch("Vertical toolbar", S.IsDockUpright, TurnToolbar);
        Switch("Tuck the toolbar away at the screen edge", S.TuckToolbar, on => S.TuckToolbar = on);
        Switch("Ghost Mode: no toolbar, hotkeys only", S.GhostMode, on => S.GhostMode = on);
        Switch("Bright ring around the mouse", S.Halo, on => S.Halo = on);
        Swatches("Ring color", [S.HaloColor], (_, rgb) => S.HaloColor = rgb);

        Section("Quick colors", "Click one to change it.");
        Swatches(null, S.QuickColors, (i, rgb) => S.QuickColors[i] = rgb);

        Section("Freeze and recap");
        Switch("Pause the video when the screen freezes", S.PauseVideoOnFreeze, on => S.PauseVideoOnFreeze = on);
        Switch("Lesson recap: save every frozen drawing", S.Recap, on => S.Recap = on);
        Folder(S.RecapFolder, path => S.RecapFolder = path);

        ClockSection();

        Section("Screenshots", "Every screenshot is copied, ready to paste.");
        Switch("Take the whole monitor without asking", S.ScreenshotWholeScreen, on => S.ScreenshotWholeScreen = on);
        Switch("Also save as a file", S.ScreenshotSaves, on => S.ScreenshotSaves = on);
        Folder(S.ScreenshotFolder, path => S.ScreenshotFolder = path);

        Section("Recorded lessons", "The voice, the sound and the size are chosen on the recording card.");
        Folder(S.LessonFolder, path => S.LessonFolder = path);

        Section("Whiteboard and blackboard");
        Switch("Cover all monitors", S.BoardOnAllMonitors, on => S.BoardOnAllMonitors = on);

        Section("Hotkeys", "Click a key, then press the new one. The first five work at any time, the last three while a replay or video is open, the rest only while drawing.");
        _page.Children.Add(_keyMessage);
        ShowConflicts();
        foreach (Command c in Enum.GetValues<Command>()) KeyRow(c);

        var reset = new Button { Content = "Reset everything", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 28, 0, 0) };
        reset.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Put every setting, color, preset and hotkey back to how it started?", "tailspen", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            Autostart.Set(false);
            _app.UseSettings(new Settings());
            Build();
        };
        _page.Children.Add(reset);
        TextBlock about = Theme.Text($"tailspen {typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3)}. It never goes online.", 12, "Quiet");
        about.Margin = new Thickness(0, 16, 0, 0);
        _page.Children.Add(about);
    }

    private TextBlock? _league, _videos;
    private Button? _deleteDrawings;
    private CheckBox? _keep;

    private void ClockSection()
    {
        Section("Replays and videos", "Drawings belong to a moment in the replay or video and come back when you return to it.");
        _keep = Switch("Keep drawings with their moment", S.KeepWithReplay, on => S.KeepWithReplay = on);
        Switch("Videos and YouTube in Chrome and Edge", S.Videos, on =>
        {
            S.Videos = on;
            _app.ApplySettings();
            _app.RegisterKeys();
            ShowConflicts();
        });
        _page.Children.Add(_videos = Theme.Text("", 12, "Quiet"));
        TextBlock league = Theme.Text("League replays");
        league.Margin = new Thickness(0, 12, 0, 2);
        _page.Children.Add(league);
        _page.Children.Add(_league = Theme.Text("", 12, "Quiet"));
        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var connect = new Button { Content = S.LeagueReplays ? "Disconnect from League" : "Connect to League", Margin = new Thickness(0, 0, 6, 0) };
        connect.Click += (_, _) =>
        {
            if (!S.LeagueReplays && !LeagueSetup.TurnOn(this)) return;
            S.LeagueReplays = !S.LeagueReplays;
            _app.ApplySettings();
            _app.RegisterKeys();
            ShowConflicts();
            connect.Content = S.LeagueReplays ? "Disconnect from League" : "Connect to League";
        };
        _deleteDrawings = new Button { Content = "Delete this replay's drawings" };
        _deleteDrawings.Click += (_, _) =>
        {
            Action? delete = _app.DeleteReplayDrawings();
            if (delete is not null && MessageBox.Show(this, $"Delete every drawing in the {_app.Replay.CanDelete} that is open? This cannot be undone.", "tailspen", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                delete();
        };
        row.Children.Add(connect);
        row.Children.Add(_deleteDrawings);
        _page.Children.Add(row);
        ShowClocks();
    }

    private void ShowClocks()
    {
        if (_league is null) return;
        _league.Text = _app.Replay.LeagueStatus;
        _videos!.Text = S.Videos ? _app.Replay.VideoStatus : "Turned off";
        _deleteDrawings!.Content = $"Delete this {_app.Replay.CanDelete}'s drawings";
        _deleteDrawings.Visibility = _app.Replay.CanDelete is not null ? Visibility.Visible : Visibility.Collapsed;
        _keep!.IsChecked = S.KeepWithReplay;
    }

    private void Section(string title, string? note = null)
    {
        TextBlock head = Theme.Text(title, 15, strong: true);
        head.Margin = new Thickness(0, 28, 0, 8);
        _page.Children.Add(head);
        if (note is null) return;
        TextBlock text = Theme.Text(note, 12, "Quiet");
        text.Margin = new Thickness(0, -4, 0, 8);
        _page.Children.Add(text);
    }

    private CheckBox Switch(string name, bool on, Action<bool> changed)
    {
        var box = new CheckBox { Content = Theme.Text(name), IsChecked = on, Margin = new Thickness(0, 6, 0, 6) };
        box.Click += (_, _) => { changed(box.IsChecked == true); _app.ApplySettings(); };
        _page.Children.Add(box);
        return box;
    }

    private void Swatches(string? name, IReadOnlyList<uint> colors, Action<int, uint> changed)
    {
        var host = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var row = new WrapPanel();
        if (name is not null)
        {
            TextBlock label = Theme.Text(name);
            label.Margin = new Thickness(0, 0, 14, 0);
            row.Children.Add(label);
        }
        host.Children.Add(row);
        _page.Children.Add(host);
        StackPanel? editor = null;
        int editing = -1;

        for (int i = 0; i < colors.Count; i++)
        {
            int index = i;
            var dot = new Ellipse { Width = 26, Height = 26, Fill = Theme.Ink(colors[i]), Stroke = Theme.Brush("Line"), StrokeThickness = 1 };
            var button = new Button { Content = dot, Padding = new Thickness(4), Background = Brushes.Transparent, Margin = new Thickness(0, 0, 4, 4), ToolTip = Hex(colors[i]) };
            button.Click += (_, _) =>
            {
                if (editor is not null) host.Children.Remove(editor);
                editor = null;
                if (editing == index) { editing = -1; return; }
                editing = index;
                editor = Editor(Theme.Rgb(((SolidColorBrush)dot.Fill).Color), rgb =>
                {
                    dot.Fill = Theme.Ink(rgb);
                    button.ToolTip = Hex(rgb);
                    changed(index, rgb);
                    _app.ApplySettings();
                });
                host.Children.Add(editor);
            };
            row.Children.Add(button);
        }
    }

    private static StackPanel Editor(uint start, Action<uint> changed)
    {
        var picker = new ColorPicker();
        picker.Show(start);
        var code = new TextBox { Text = Hex(start), Width = 96, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        picker.Picked += rgb => { code.Text = Hex(rgb); changed(rgb); };
        code.TextChanged += (_, _) =>
        {
            if (!code.IsKeyboardFocused || !TryHex(code.Text, out uint rgb)) return;
            picker.Show(rgb);
            changed(rgb);
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
        row.Children.Add(picker);
        row.Children.Add(code);
        return row;
    }

    private static string Hex(uint rgb) => $"#{rgb:X6}";
    private static bool TryHex(string text, out uint rgb)
    {
        text = text.Trim().TrimStart('#');
        return uint.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out rgb) && text.Length == 6;
    }

    private void Folder(string path, Action<string> changed)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        var open = new Button { Content = "Open", Margin = new Thickness(6, 0, 0, 0) };
        var pick = new Button { Content = "Change", Margin = new Thickness(12, 0, 0, 0) };
        TextBlock text = Theme.Text(path, 12, "Quiet");
        DockPanel.SetDock(open, Dock.Right);
        DockPanel.SetDock(pick, Dock.Right);
        row.Children.Add(open);
        row.Children.Add(pick);
        row.Children.Add(text);
        pick.Click += (_, _) =>
        {
            var dialog = new OpenFolderDialog { Title = "Save in" };
            if (dialog.ShowDialog(this) != true) return;
            text.Text = dialog.FolderName;
            changed(dialog.FolderName);
            _app.ApplySettings();
        };
        open.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(text.Text);
                Process.Start(new ProcessStartInfo(text.Text) { UseShellExecute = true });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                MessageBox.Show(this, "That folder could not be opened.\n\n" + e.Message, "tailspen");
            }
        };
        _page.Children.Add(row);
    }

    // --- Hotkeys

    private static string NameOf(Command c) => c switch
    {
        Command.Draw => "Draw (hold, or tap to keep on)",
        Command.Freeze => "Freeze the screen, or go back",
        Command.GhostMode => "Ghost Mode",
        Command.Record => "Record a lesson: open, start, stop",
        Command.PauseRecording => "Pause the recording, or go on",
        Command.Leave => "Stop drawing, or go back",
        Command.Area => "Area brush",
        Command.GroundCircle => "Ground circle",
        Command.GroundPath => "Ground path",
        Command.Step => "Numbered steps",
        Command.PreviousColor => "Previous color",
        Command.NextColor => "Next color",
        Command.FadeOnOff => "Fading on or off",
        Command.FadeTime => "Fade time, then turn the wheel",
        >= Command.Preset1 and <= Command.Preset5 => $"Preset {c - Command.Preset1 + 1}",
        Command.Halo => "Ring around the mouse",
        Command.PreviousDrawing => "Go to the previous drawing",
        Command.NextDrawing => "Go to the next drawing",
        Command.KeepWithReplay => "Keep drawings with their moment, or not",
        _ => c.ToString(),
    };

    private void KeyRow(Command command)
    {
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var key = new Button { Content = S.Keys[command].Name(), MinWidth = 150 };
        DockPanel.SetDock(key, Dock.Right);
        key.Click += (_, _) => Listen(command);
        _keys[command] = key;
        row.Children.Add(key);
        row.Children.Add(Theme.Text(NameOf(command)));
        _page.Children.Add(row);
    }

    private void Listen(Command command)
    {
        StopListening();
        _listening = command;
        _keys[command].Content = "Press a key...";
        _app.KeysSuspended = true;
    }

    private void StopListening()
    {
        if (_listening is not { } command) return;
        _listening = null;
        _keys[command].Content = S.Keys[command].Name();
        _app.KeysSuspended = false;
        ShowConflicts();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_listening is not { } command) return;
        Key pressed = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, Key.DeadCharProcessed => e.DeadCharProcessedKey, _ => e.Key };
        if (pressed is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
        e.Handled = true;
        ModifierKeys m = System.Windows.Input.Keyboard.Modifiers;
        var choice = new KeyChoice(Keyboard.ScanCode(KeyInterop.VirtualKeyFromKey(pressed)), m.HasFlag(ModifierKeys.Control), m.HasFlag(ModifierKeys.Shift), m.HasFlag(ModifierKeys.Alt));
        if (choice.ScanCode == 0)
        {
            StopListening();
            _keyMessage.Text = "That key cannot be used. Try another one.";
            return;
        }
        Command? owner = S.Keys.Where(k => k.Key != command && k.Value == choice).Select(k => (Command?)k.Key).FirstOrDefault();
        if (owner is null) S.Keys[command] = choice;
        StopListening();
        if (owner is { } other) _keyMessage.Text = $"{choice.Name()} is already used for \"{NameOf(other)}\". Change that one first.";
        _app.ApplySettings();
    }

    private void ShowConflicts() => _keyMessage.Text = _app.ConflictingKeys.Count == 0 ? "" :
        "Another app already uses: " + string.Join(", ", _app.ConflictingKeys.Select(c => $"{S.Keys[c].Name()} ({NameOf(c)})")) + ". Pick other keys for these.";
}

/// <summary>Starts tailspen when the user signs in, through their own part of the registry.</summary>
internal static class Autostart
{
    private const string Place = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Set(bool on)
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(Place);
            if (on) key.SetValue("tailspen", $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("tailspen", throwOnMissingValue: false);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Write("Could not change starting with Windows: " + e);
        }
    }
}
