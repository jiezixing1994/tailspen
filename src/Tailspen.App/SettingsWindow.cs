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
    /// <summary>One page for each thing the user may come here to change.</summary>
    private enum Topic { General, Colors, Freeze, Replays, Recording, Hotkeys }

    private readonly Controller _app;
    private readonly StackPanel _page = new() { Margin = new Thickness(32, 24, 32, 32), MaxWidth = 560 };
    private readonly ScrollViewer _scroll;
    private readonly Dictionary<Command, (Button Key, TextBlock Message)> _keys = [];
    private Topic _topic;
    private Command? _listening;

    public SettingsWindow(Controller app)
    {
        _app = app;
        Title = "tailspen settings";
        Width = 800;
        Height = 660;
        MinWidth = 640;
        MinHeight = 420;
        Background = Theme.Brush("Page");
        FontFamily = Theme.Font;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;

        var topics = new StackPanel { Width = 184, Margin = new Thickness(14, 20, 14, 14) };
        TextBlock title = Theme.Text("Settings", 21, strong: true);
        title.Margin = new Thickness(11, 0, 0, 14);
        topics.Children.Add(title);
        foreach (Topic topic in Enum.GetValues<Topic>())
        {
            var name = new TextBlock { Text = NameOf(topic), FontSize = 13 };
            var choice = new RadioButton { Style = Theme.Style("Choice"), GroupName = "settings", Content = name, IsChecked = topic == _topic, Padding = new Thickness(11, 9, 11, 9), Margin = new Thickness(0, 0, 0, 2), HorizontalContentAlignment = HorizontalAlignment.Left };
            choice.Checked += (_, _) => Open(topic);
            topics.Children.Add(choice);
            _topics.Add(choice);
        }
        var side = new Border { Background = Theme.Brush("Side"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(0, 0, 1, 0), Child = topics };
        DockPanel.SetDock(side, Dock.Left);
        var all = new DockPanel();
        all.Children.Add(side);
        all.Children.Add(_scroll = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = all;

        SourceInitialized += (_, _) => Native.DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, 1, sizeof(int));
        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => StopListening();
        Closed += (_, _) => { StopListening(); _app.Refreshed -= OnRefreshed; };
        _app.Refreshed += OnRefreshed;
        Build();
    }

    private readonly List<RadioButton> _topics = [];
    private CheckBox? _vertical;
    private Settings S => _app.Settings;

    private static string NameOf(Topic topic) => topic switch
    {
        Topic.Colors => "Drawing and colors", Topic.Freeze => "Freeze and screenshots", Topic.Replays => "Replays and videos", Topic.Recording => "Recorded lessons", _ => topic.ToString(),
    };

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

    private void Open(Topic topic)
    {
        StopListening();
        _topic = topic;
        Build();
        _scroll.ScrollToTop();
    }

    /// <summary>For pictures in the documentation.</summary>
    internal void ShowPage(int number) => _topics[number].IsChecked = true;

    private void Build()
    {
        _page.Children.Clear();
        _keys.Clear();
        (_vertical, _league, _videos, _deleteDrawings, _keep) = (null, null, null, null, null);
        TextBlock title = Theme.Text(NameOf(_topic), 17, strong: true);
        title.Margin = new Thickness(0, 0, 0, 10);
        _page.Children.Add(title);
        switch (_topic)
        {
            case Topic.General: BuildGeneral(); break;
            case Topic.Colors: BuildColors(); break;
            case Topic.Freeze: BuildFreeze(); break;
            case Topic.Replays: BuildReplays(); break;
            case Topic.Recording: BuildRecording(); break;
            case Topic.Hotkeys: BuildHotkeys(); break;
        }
    }

    private void BuildGeneral()
    {
        Switch("Start with Windows", S.StartWithWindows, on => { S.StartWithWindows = on; Autostart.Set(on); });
        Switch("Show short notes by the mouse", S.ShowHints, on => S.ShowHints = on);
        Section("Toolbar", "Drag it to any edge of the screen.");
        _vertical = Switch("Upright", S.IsDockUpright, TurnToolbar);
        Switch("Tuck it away at the edge until the mouse gets there", S.TuckToolbar, on => S.TuckToolbar = on);
        Switch($"Ghost Mode: hide it and use keys only ({_app.NameOfKey(Command.GhostMode)})", S.GhostMode, on => S.GhostMode = on);
        Section("Start over");
        var reset = new Button { Content = "Reset everything", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        reset.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Put every setting, color, preset and hotkey back to how it started?", "tailspen", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            Autostart.Set(false);
            _app.UseSettings(new Settings { KeysShown = true });
            Build();
        };
        _page.Children.Add(reset);
        TextBlock about = Theme.Text($"tailspen {typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3)}. It never goes online.", 12, "Quiet");
        about.Margin = new Thickness(0, 24, 0, 0);
        _page.Children.Add(about);
    }

    private void BuildColors()
    {
        Switch("The mouse wheel changes the size", S.WheelChangesSize, on => S.WheelChangesSize = on);
        Switch("Bright ring around the mouse", S.Halo, on => S.Halo = on);
        Swatches("Color of the ring", [S.HaloColor], (_, rgb) => S.HaloColor = rgb);
        Section("Quick colors", "Click one to change it.");
        Swatches(null, S.QuickColors, (i, rgb) => S.QuickColors[i] = rgb);
        Section("Whiteboard and blackboard");
        Switch("Cover all monitors", S.BoardOnAllMonitors, on => S.BoardOnAllMonitors = on);
    }

    private void BuildFreeze()
    {
        Switch("Pause the video when the screen freezes", S.PauseVideoOnFreeze, on => S.PauseVideoOnFreeze = on);
        Switch("Keep the last frozen drawing and the boards after closing", S.KeepDrawings, on => S.KeepDrawings = on);
        Switch("Lesson recap: save a picture of every frozen drawing", S.Recap, on => S.Recap = on);
        Folder(S.RecapFolder, path => S.RecapFolder = path);
        Section("Screenshots", "Every screenshot is copied, ready to paste.");
        Switch("Take the whole monitor without asking", S.ScreenshotWholeScreen, on => S.ScreenshotWholeScreen = on);
        Switch("Also save as a file", S.ScreenshotSaves, on => S.ScreenshotSaves = on);
        Folder(S.ScreenshotFolder, path => S.ScreenshotFolder = path);
    }

    private void BuildRecording()
    {
        Quiet("The voice, the sound and the size are chosen on the recording card. Finished lessons go here:");
        Folder(S.LessonFolder, path => S.LessonFolder = path);
    }

    private void BuildHotkeys()
    {
        Quiet("Click a key, then press the new one. If another action has it, the two trade keys.");
        KeyGroup("At any time", "With Ctrl, Alt or a function key, so that typing elsewhere still works.", Settings.IsGlobal);
        KeyGroup("While you draw", $"Ctrl + Z and Ctrl + Y work too.", c => !Settings.IsGlobal(c) && !Settings.IsForReplay(c));
        KeyGroup("While a replay or video is open", null, Settings.IsForReplay);
        ShowConflicts();
    }

    private TextBlock? _league, _videos;
    private Button? _deleteDrawings;
    private CheckBox? _keep;

    private void BuildReplays()
    {
        Quiet("Drawings belong to a moment in the replay or video and come back when you return to it.");
        _keep = Switch("Keep drawings with their moment", S.KeepWithReplay, on => S.KeepWithReplay = on);
        Switch("Videos and YouTube in Chrome and Edge", S.Videos, on =>
        {
            S.Videos = on;
            _app.ApplySettings();
            _app.RegisterKeys();
            ShowConflicts();
        });
        _page.Children.Add(_videos = Theme.Text("", 12, "Quiet"));
        Section("League replays");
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

    private void Quiet(string text)
    {
        TextBlock note = Theme.Text(text, 12, "Quiet");
        note.Margin = new Thickness(0, -4, 0, 8);
        _page.Children.Add(note);
    }

    private void Section(string title, string? note = null)
    {
        TextBlock head = Theme.Text(title, 15, strong: true);
        head.Margin = new Thickness(0, 28, 0, 8);
        _page.Children.Add(head);
        if (note is not null) Quiet(note);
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
        Command.LastFrozen => "Bring back the last frozen drawing",
        Command.Help => "Show the keys",
        Command.GhostMode => "Ghost Mode: hide or show the toolbar",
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

    private void KeyGroup(string title, string? note, Func<Command, bool> belongs)
    {
        Section(title, note);
        foreach (Command command in Enum.GetValues<Command>().Where(belongs))
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var key = new Button { Content = S.Keys[command].Name(), MinWidth = 150 };
            DockPanel.SetDock(key, Dock.Right);
            key.Click += (_, _) => Listen(command);
            row.Children.Add(key);
            row.Children.Add(Theme.Text(NameOf(command)));
            _page.Children.Add(row);
            TextBlock message = Theme.Text("", 12, "Warning");
            message.Margin = new Thickness(0, 0, 0, 6);
            message.Visibility = Visibility.Collapsed;
            _page.Children.Add(message);
            _keys[command] = (key, message);
        }
    }

    private void Listen(Command command)
    {
        StopListening();
        _listening = command;
        _keys[command].Key.Content = "Press a key...";
        _app.KeysSuspended = true;
    }

    private void StopListening()
    {
        if (_listening is null) return;
        _listening = null;
        _app.KeysSuspended = false;
        ShowKeys();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_listening is not { } command) return;
        Key pressed = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, Key.DeadCharProcessed => e.DeadCharProcessedKey, _ => e.Key };
        if (pressed is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
        e.Handled = true;
        ModifierKeys m = System.Windows.Input.Keyboard.Modifiers;
        var choice = new KeyChoice(Keyboard.ScanCode(KeyInterop.VirtualKeyFromKey(pressed)), m.HasFlag(ModifierKeys.Control), m.HasFlag(ModifierKeys.Shift), m.HasFlag(ModifierKeys.Alt));
        KeyChange change = S.ChangeKey(command, choice);
        StopListening(); // takes the keys again, so a clash with another program is known below
        if (change is { Changed: true, SwappedWith: { } other }) Say(other, $"Traded with \"{NameOf(command)}\".", "Quiet");
        else if (!change.Changed) Say(command, choice.ScanCode == 0 ? "That key cannot be used. Try another one." :
            change.SwappedWith is { } owner ? $"{choice.Name()} belongs to \"{NameOf(owner)}\", which works at any time and cannot take {S.Keys[command].Name()} for it. Give that one another key first." :
            $"{choice.Name()} is needed for typing. Add Ctrl or Alt, or use a function key.", "Warning");
        _app.ApplySettings();
    }

    private void Say(Command command, string text, string color)
    {
        if (!_keys.TryGetValue(command, out var row)) return;
        row.Message.Text = text;
        row.Message.Foreground = Theme.Brush(color);
        row.Message.Visibility = Visibility.Visible;
    }

    private void ShowKeys()
    {
        foreach ((Command command, (Button key, TextBlock message)) in _keys)
        {
            key.Content = S.Keys[command].Name();
            message.Visibility = Visibility.Collapsed;
        }
        ShowConflicts();
    }

    private void ShowConflicts()
    {
        foreach (Command c in _app.ConflictingKeys) Say(c, "Another program already uses this key. Pick another one.", "Warning");
    }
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
