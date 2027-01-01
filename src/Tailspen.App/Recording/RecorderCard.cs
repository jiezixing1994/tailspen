using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;
using Tailspen.Core;
using Tailspen.Core.Recording;

namespace Tailspen.App.Recording;

/// <summary>
/// The card for recording a lesson: first the choices, then the running recording, then the finished video. It is on
/// screen whenever a microphone is open, also in Ghost Mode, and never in the video.
/// </summary>
internal sealed class RecorderCard : FloatingWindow
{
    private enum Face { None, Choices, Starting, Running, Saving, Saved }

    private const double Inside = 286;

    /// <summary>A microphone that works always has a little noise. Exact silence means it is switched off.</summary>
    private static readonly TimeSpan SilenceIsOdd = TimeSpan.FromSeconds(6);

    private readonly Controller _app;
    private readonly Border _card;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly LevelBar _level = new();
    private readonly TextBlock _note = Theme.Text("", 12, "Quiet"), _time = Theme.Text("", 15, strong: true), _size = Theme.Text("", 12, "Quiet");
    private readonly Ellipse _dot = new() { Width = 11, Height = 11, Margin = new Thickness(0, 1, 9, 0), VerticalAlignment = VerticalAlignment.Center };
    private Face _face;
    private Button? _start, _mute, _pause;
    private IReadOnlyList<Microphone> _microphones = [];
    private SoundSource? _tryOut;       // lets the user see that the voice arrives before the lesson starts
    private Recorder? _recorder;
    private string _voiceName = "";
    private TimeSpan _lastSound;        // when the microphone last delivered anything
    private string _problem = "";
    private Int32Rect _screen;
    private DateTime _closeAt = DateTime.MaxValue;
    private (int X, int Y, double Right, double Top)? _drag;

    public RecorderCard(Controller app) : base(clickThrough: false, hiddenFromStudents: true)
    {
        _app = app;
        Title = "tailspen recording";
        Content = _card = new Border
        {
            Background = Theme.Brush("Panel"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 13, 16, 14), Margin = new Thickness(8),
        };
        _watch.Tick += (_, _) => Watch();
        SizeChanged += (_, _) => Place();
        ContentRendered += (_, _) => Place();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        _card.MouseLeftButtonDown += StartDrag;
        _card.MouseMove += Drag;
        _card.MouseLeftButtonUp += (_, _) => _card.ReleaseMouseCapture();
        _card.LostMouseCapture += (_, _) => EndDrag();
    }

    private Settings S => _app.Settings;
    public bool IsRecording => _recorder is not null;

    // For the self-check
    internal Lesson? Last { get; private set; }
    internal bool IsRunning => _face == Face.Running;
    internal bool IsPaused => _recorder is { IsPaused: true };
    internal TimeSpan Length => _recorder?.Length ?? TimeSpan.Zero;
    internal string Message => _note.Text;

    /// <summary>No window of this program that covers the screen is above it.</summary>
    internal bool IsOnTop
    {
        get
        {
            Point p = _card.PointToScreen(new Point(_card.ActualWidth / 2, 4));
            return Native.WindowFromPoint(new Native.POINT { X = (int)p.X, Y = (int)p.Y }) == Handle;
        }
    }

    /// <summary>What the card looks like. Windows leaves it out of every copy of the screen.</summary>
    internal System.Windows.Media.Imaging.BitmapSource Picture()
    {
        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(ActualWidth * 2), (int)(ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        picture.Render((Visual)Content);
        return Theme.Frozen(picture);
    }

    // --- What the key and the toolbar button do

    /// <summary>The hotkey: opens the card, then starts, then stops.</summary>
    public void Press()
    {
        switch (_face)
        {
            case Face.None or Face.Saved: Open(); break;
            case Face.Choices: Start(); break;
            case Face.Starting: _recorder?.Stop(); break; // changed their mind
            case Face.Running: Stop(); break;
        }
    }

    /// <summary>The toolbar button: opens and closes the card, but never stops a recording by a stray click.</summary>
    public void Toggle()
    {
        if (_face is Face.None or Face.Saved) Open();
        else if (_face == Face.Choices) CloseCard();
        else Raise();
    }

    public void PauseOrResume()
    {
        if (_recorder is not { } r || _face != Face.Running) return;
        if (r.IsPaused) r.Resume();
        else r.Pause();
        _lastSound = SoundSource.Now;
        _problem = "";
        _app.Tell(r.IsPaused ? "Recording paused" : "Recording again");
        ShowRunning();
    }

    /// <summary>The computer was locked or goes to sleep. It stays paused until the user goes on.</summary>
    public void PauseForAbsence()
    {
        if (_face == Face.Choices) CloseCard(); // it holds the microphone open
        if (_recorder is not { IsPaused: false } r) return;
        r.Pause();
        _problem = "Paused because the computer was locked or asleep.";
        if (_face == Face.Running) ShowRunning();
    }

    /// <summary>Takes the card away, unless a lesson is being recorded.</summary>
    public void CloseChoices()
    {
        if (_face is Face.Choices or Face.Saved) CloseCard();
    }

    /// <summary>For quitting: ends a recording and waits for its file.</summary>
    /// <returns>False if it took too long. The next start finishes the file then.</returns>
    public bool Close(TimeSpan limit)
    {
        EndTryOut();
        if (_recorder is not { } r) return true;
        r.Stop();
        return r.Finished.Wait(limit);
    }

    // --- Choices

    private void Open()
    {
        (int x, int y) = Screens.Mouse;
        _screen = Screens.At(x, y);
        _microphones = SoundSource.Microphones();
        _problem = "";
        if (S.RecordMicrophone is { Length: > 0 } last && _microphones.All(m => m.Id != last))
        {
            S.RecordMicrophone = null; // ask again, instead of recording a lesson without the voice
            _problem = "The microphone you used last is not connected.";
        }
        ShowChoices();
        TryOut();
    }

    private void ShowChoices()
    {
        _face = Face.Choices;
        var page = Page();
        page.Children.Add(Header("Record a lesson"));

        page.Children.Add(Label("Your voice"));
        foreach (Microphone m in _microphones) page.Children.Add(Option("voice", m.Name, S.RecordMicrophone == m.Id, () => ChooseVoice(m.Id)));
        page.Children.Add(Option("voice", _microphones.Count == 0 ? "No voice (no microphone found)" : "No voice", S.RecordMicrophone == "", () => ChooseVoice("")));
        Adopt(page, _level, new Thickness(2, 7, 0, 0));
        Adopt(page, _note, new Thickness(2, 6, 0, 0));

        var computer = new CheckBox { Content = Theme.Text("Sound from the computer"), IsChecked = S.RecordComputerSound, Margin = new Thickness(0, 14, 0, 0), ToolTip = "The sound of the replay or video. Wear headphones, or your microphone hears it a second time." };
        computer.Click += (_, _) => { S.RecordComputerSound = computer.IsChecked == true; _app.ApplySettings(); };
        page.Children.Add(computer);

        page.Children.Add(Label("Picture"));
        var picture = Row();
        foreach (bool small in new[] { false, true })
        {
            VideoFormat f = VideoFormat.For(_screen.Width, _screen.Height, small);
            picture.Children.Add(Option("picture", small ? "Small" : "Sharp", S.RecordSmall == small, () => { S.RecordSmall = small; _app.ApplySettings(); },
                $"{f.Width} by {f.Height}. A minute takes up to {f.MegabytesPerMinute:0} MB, often much less."));
        }
        page.Children.Add(picture);

        IReadOnlyList<Int32Rect> screens = [.. Screens.All().OrderBy(m => m.X).ThenBy(m => m.Y)];
        if (screens.Count > 1)
        {
            page.Children.Add(Label("Screen, from left to right"));
            var row = Row();
            for (int i = 0; i < screens.Count; i++)
            {
                Int32Rect m = screens[i];
                row.Children.Add(Option("screen", $"{i + 1}", m == _screen, () => _screen = m, $"{m.Width} by {m.Height}"));
            }
            page.Children.Add(row);
        }

        _start = Action("Start recording", Icons.Record, Start, KeyName(Command.Record));
        _start.Margin = new Thickness(0, 16, 0, 0);
        page.Children.Add(_start);
        Display(page);
        Watch();
    }

    internal void ChooseVoice(string id)
    {
        S.RecordMicrophone = id;
        _problem = "";
        _app.ApplySettings();
        ShowChoices();
        TryOut();
        Watch();
    }

    /// <summary>Opens the chosen microphone, so its level shows. Nothing is kept.</summary>
    private void TryOut()
    {
        EndTryOut();
        _lastSound = SoundSource.Now;
        if (_face == Face.Choices && S.RecordMicrophone is { Length: > 0 } id) _tryOut = new SoundSource(id, (_, _) => { });
    }

    private void EndTryOut()
    {
        _tryOut?.Dispose();
        _tryOut = null;
    }

    // --- Recording

    private async void Start()
    {
        if (S.RecordMicrophone is not { } microphone)
        {
            _problem = "Choose your microphone first, or \"No voice\".";
            Watch();
            return;
        }
        _voiceName = _microphones.FirstOrDefault(m => m.Id == microphone)?.Name ?? "";
        _problem = "";
        EndTryOut();
        _face = Face.Starting;
        S.LastLessonFolder = S.LessonFolder;
        string screen = Screens.NameAt(_screen.X + _screen.Width / 2, _screen.Y + _screen.Height / 2) ?? "";
        var recorder = new Recorder(new(screen, microphone.Length > 0 ? microphone : null, S.RecordComputerSound, S.RecordSmall, S.LessonFolder));
        _recorder = recorder;
        ShowRunning();
        try
        {
            await recorder.Started;
            _lastSound = SoundSource.Now;
            if (_face != Face.Starting) return;
            _face = Face.Running;
            ShowRunning();
            _app.Tell(microphone.Length > 0 ? "Recording, with your voice" : "Recording, without your voice");
        }
        catch (Exception e)
        {
            await recorder.Finished;
            _recorder = null;
            ShowChoices();
            TryOut();
            _problem = e.Message;
            Watch();
            _app.ApplySettings(); // the toolbar's button
            return;
        }
        Finish(await recorder.Finished);
    }

    private void Stop()
    {
        if (_recorder is not { } r) return;
        _face = Face.Saving;
        ShowRunning();
        r.Stop();
    }

    private void ShowRunning()
    {
        bool running = _face == Face.Running;
        var page = Page();
        var top = new DockPanel();
        var right = Row();
        DockPanel.SetDock(right, Dock.Right);
        if (_recorder is { HasVoice: true } r)
        {
            _mute = Small(r.IsMuted ? Icons.MicrophoneOff : Icons.Microphone, r.IsMuted ? "Turn the microphone on again" : "Mute: closes the microphone", ToggleMute);
            right.Children.Add(_mute);
        }
        bool paused = _recorder is { IsPaused: true };
        _pause = Small(paused ? Icons.Play : Icons.Pause, (paused ? "Go on" : "Pause") + KeyName(Command.PauseRecording), PauseOrResume);
        right.Children.Add(_pause);
        right.Children.Add(Small(Icons.Stop, "Stop and save" + KeyName(Command.Record), Stop));
        right.IsEnabled = running;
        right.Opacity = running ? 1 : 0.36;
        top.Children.Add(right);
        Adopt(top, _dot, _dot.Margin);
        Adopt(top, _time, default);
        Adopt(top, _size, new Thickness(10, 2, 0, 0));
        page.Children.Add(top);
        if (_recorder is { HasVoice: true }) Adopt(page, _level, new Thickness(2, 11, 0, 0));
        Adopt(page, _note, new Thickness(2, 7, 0, 0));
        Display(page);
        Watch();
        _app.ApplySettings();
    }

    private void ToggleMute()
    {
        if (_recorder is not { } r) return;
        r.SetMuted(!r.IsMuted);
        _lastSound = SoundSource.Now;
        ShowRunning();
    }

    // --- Afterwards

    private void Finish(Lesson lesson)
    {
        _recorder = null;
        Last = lesson;
        _face = Face.Saved;
        bool any = lesson.Files.Count > 0;
        var page = Page();
        page.Children.Add(Header(any ? "Lesson saved" : "Nothing was saved"));
        if (any)
        {
            long bytes = lesson.Files.Sum(f => File.Exists(f) ? new FileInfo(f).Length : 0);
            TextBlock about = Theme.Text($"{Clock(lesson.Length)}, {Megabytes(bytes)}{(lesson.Files.Count > 1 ? $", in {lesson.Files.Count} files" : "")}", 12, "Quiet");
            about.Margin = new Thickness(0, 5, 0, 0);
            page.Children.Add(about);
        }
        if (lesson.Problem is { } problem)
        {
            TextBlock text = Theme.Text(problem, 12, "Warning");
            text.Margin = new Thickness(0, 5, 0, 0);
            page.Children.Add(text);
        }
        if (any)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 13, 0, 0) };
            row.Children.Add(Small("Play", "Open the video", () => Shell(lesson.Files[0])));
            row.Children.Add(Small("Copy", "Copy the file, to paste it into a chat or a folder", () => CopyFiles(lesson.Files)));
            row.Children.Add(Small("Folder", "Show it in its folder", () => Shell("explorer.exe", $"/select,\"{lesson.Files[0]}\"")));
            row.Children.Add(Small("Delete", "Move it to the recycle bin", () => Delete(lesson.Files)));
            page.Children.Add(row);
        }
        _closeAt = lesson.Problem is null ? DateTime.Now.AddSeconds(30) : DateTime.MaxValue;
        Display(page);
        _app.ApplySettings();
    }

    private void CopyFiles(IReadOnlyList<string> files)
    {
        try
        {
            Clipboard.SetFileDropList([.. files]);
            _app.Tell("Copied. Paste it with Ctrl + V");
        }
        catch (ExternalException) { _app.Tell("Another program is using the clipboard. Try again"); }
    }

    private void Delete(IReadOnlyList<string> files)
    {
        try
        {
            foreach (string f in files.Where(File.Exists)) FileSystem.DeleteFile(f, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            _app.Tell("Moved to the recycle bin");
            CloseCard();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { _app.Tell("It could not be deleted. A program may have it open"); }
    }

    private void Shell(string file, string arguments = "")
    {
        try { Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { _app.Tell("Windows could not open it"); }
    }

    private void CloseCard()
    {
        EndTryOut();
        _face = Face.None;
        _watch.Stop();
        Hide();
        _app.ApplySettings();
    }

    // --- Keeping it up to date

    private void Watch()
    {
        switch (_face)
        {
            case Face.Choices:
                ShowLevel(_tryOut);
                string? voice = S.RecordMicrophone;
                if (_start is not null) _start.Opacity = voice is null ? 0.5 : 1;
                _level.Visibility = voice is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
                Note(_problem.Length > 0 ? _problem : voice switch
                {
                    null when _microphones.Count == 0 => "Connect a microphone and open this card again, or choose \"No voice\".",
                    null => "Choose your microphone. It is only used while this card is open.",
                    "" => "The video will have no voice.",
                    _ => VoiceTrouble(_tryOut) ?? "Say something. The bar should move.",
                }, warn: _problem.Length > 0 || VoiceTrouble(_tryOut) is not null);
                break;

            case Face.Starting or Face.Running or Face.Saving when _recorder is { } r:
                bool paused = r.IsPaused, stuck = r.IsStuck && _face != Face.Saving;
                _dot.Fill = Theme.Brush(paused || stuck ? "Warning" : _face == Face.Running ? "Recording" : "Quiet");
                _dot.Opacity = _face == Face.Running && !paused && DateTime.Now.Millisecond >= 600 ? 0.45 : 1;
                _time.Text = _face switch { Face.Starting => "Starting", Face.Saving => "Saving", _ => Clock(r.Length) + (paused ? "  Paused" : "") };
                _size.Text = _face == Face.Running && !paused && r.Bytes > 0 ? Megabytes(r.Bytes) : "";
                SoundSource? open = r.VoiceSource;
                ShowLevel(open);
                _level.Opacity = open is null ? 0.36 : 1;
                string? trouble = stuck ? "Nothing is being recorded right now. If this stays, stop and start again." : r.HasVoice && !r.IsMuted && !paused && _face == Face.Running ? VoiceTrouble(open) : null;
                Note(trouble ?? (_problem.Length > 0 ? _problem : paused ? "The microphone is off and nothing is recorded."
                    : !r.HasVoice ? "Without your voice" : r.IsMuted ? "Muted. Your voice is not recorded." : _voiceName), warn: trouble is not null || _problem.Length > 0 || r.IsMuted);
                break;

            case Face.Saved:
                if (IsMouseOver) _closeAt = _closeAt == DateTime.MaxValue ? _closeAt : DateTime.Now.AddSeconds(30);
                else if (DateTime.Now > _closeAt) CloseCard();
                break;
        }
    }

    private void ShowLevel(SoundSource? source)
    {
        float level = source?.TakeLevel() ?? 0;
        if (level > 0) _lastSound = SoundSource.Now;
        _level.Show(level);
    }

    private string? VoiceTrouble(SoundSource? source) =>
        source is { Opened.IsFaulted: true, Works: false } ? "The microphone cannot be used right now. Check Windows Settings, Privacy, Microphone." :
        source is { Opened.IsCompleted: true, Works: false } ? "The microphone is gone. It is used again when it comes back." :
        SoundSource.Now - _lastSound > SilenceIsOdd ? "No sound at all from this microphone. Is it switched off?" : null;

    private void Note(string text, bool warn)
    {
        if (_note.Text != text) _note.Text = text;
        _note.Foreground = Theme.Brush(warn ? "Warning" : "Quiet");
    }

    private static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : $"{(int)t.TotalMinutes}:{t:ss}";
    private static string Megabytes(long bytes) => bytes >= 1_000_000_000 ? $"{bytes / 1e9:0.0} GB" : $"{bytes / 1e6:0.#} MB";

    // --- Building blocks

    private static StackPanel Page() => new() { Width = Inside };
    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal };

    private void Display(UIElement page)
    {
        _card.Child = page;
        if (!IsVisible) Show();
        _watch.Start();
        UpdateLayout();
        Place();
        Raise();
    }

    /// <summary>Puts a part that is kept between pages onto this one.</summary>
    private static void Adopt(Panel to, FrameworkElement part, Thickness margin)
    {
        (part.Parent as Panel)?.Children.Remove(part);
        part.Margin = margin;
        part.Visibility = Visibility.Visible;
        part.Opacity = 1;
        to.Children.Add(part);
    }

    private DockPanel Header(string title)
    {
        var row = new DockPanel();
        Button close = Small(Icons.Close, "Close", CloseCard);
        close.Margin = new Thickness(0, -4, -6, -4);
        DockPanel.SetDock(close, Dock.Right);
        row.Children.Add(close);
        row.Children.Add(Theme.Text(title, 15, strong: true));
        return row;
    }

    private static TextBlock Label(string text)
    {
        TextBlock label = Theme.Text(text, 12, "Quiet");
        label.Margin = new Thickness(0, 14, 0, 5);
        return label;
    }

    private RadioButton Option(string group, string name, bool chosen, Action choose, string? tip = null)
    {
        TextBlock text = Theme.Text(name);
        text.ClearValue(TextBlock.ForegroundProperty); // the style decides
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.MaxWidth = Inside - 48;
        var option = new RadioButton { Style = Theme.Style("Choice"), GroupName = "lesson " + group, Content = group == "voice" ? WithDot(text, chosen) : text, IsChecked = chosen, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = tip ?? name };
        option.Click += (_, _) => choose();
        return option;
    }

    /// <summary>Names of microphones look like plain text. The dot shows that one of them has to be picked.</summary>
    private static StackPanel WithDot(TextBlock text, bool chosen)
    {
        var dot = new Grid { Width = 14, Height = 14, Margin = new Thickness(0, 1, 9, 0) };
        dot.Children.Add(new Ellipse { Stroke = Theme.Brush(chosen ? "Accent" : "Quiet"), StrokeThickness = 1.5 });
        if (chosen) dot.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Theme.Brush("Accent") });
        var row = Row();
        row.Children.Add(dot);
        row.Children.Add(text);
        return row;
    }

    private static Button Action(string name, Geometry icon, Action click, string key)
    {
        var row = Row();
        FrameworkElement picture = Icons.Show(icon, 18, Theme.Brush("Recording"));
        picture.Margin = new Thickness(0, 0, 9, 0);
        row.Children.Add(picture);
        row.Children.Add(Theme.Text(name, strong: true));
        row.Children.Add(Theme.Text(key, 12, "Quiet"));
        var button = new Button { Content = row, Padding = new Thickness(14, 9, 14, 9), Focusable = false };
        button.Click += (_, _) => click();
        return button;
    }

    private static Button Small(Geometry icon, string tip, Action click)
    {
        var button = new Button { Content = Icons.Show(icon, 18, Theme.Brush("Text")), Padding = new Thickness(7), Margin = new Thickness(4, 0, 0, 0), Background = Brushes.Transparent, BorderThickness = default, ToolTip = tip, Focusable = false };
        button.Click += (_, _) => click();
        return button;
    }

    private static Button Small(string name, string tip, Action click)
    {
        var button = new Button { Content = Theme.Text(name), Padding = new Thickness(13, 6, 13, 6), Margin = new Thickness(0, 0, 6, 0), ToolTip = tip, Focusable = false };
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>The key in brackets, or nothing if another program owns it.</summary>
    private string KeyName(Command c) => _app.ConflictingKeys.Contains(c) ? "" : $"  ({S.Keys[c].Name()})";

    // --- Place

    /// <summary>Its top right corner stays where it is, so it grows away from the corner of the screen.</summary>
    public void Place()
    {
        if (Handle == 0 || !IsVisible || ActualWidth == 0) return;
        double right, top;
        if (_drag is { } held) (right, top) = (held.Right + Screens.Mouse.X - held.X, held.Top + Screens.Mouse.Y - held.Y);
        else if (S is { RecorderX: { } x, RecorderY: { } y }) (right, top) = (x, y);
        else
        {
            Area first = Screens.Free(_screen);
            (right, top) = (first.X + first.Width - 12 * Scale, first.Y + 60 * Scale); // below the buttons of a full window
        }
        double width = ActualWidth * Scale, height = ActualHeight * Scale;
        Area screen = Screens.Free(Screens.At((int)(right - width / 2), (int)(top + 20)));
        right = Math.Clamp(right, Math.Min(screen.X + width, screen.X + screen.Width), screen.X + screen.Width);
        top = Math.Clamp(top, screen.Y, Math.Max(screen.Y, screen.Y + screen.Height - height));
        MoveTo((int)(right - width), (int)top);
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        Point corner = PointToScreen(new Point(ActualWidth, 0));
        (int x, int y) = Screens.Mouse;
        _drag = (x, y, corner.X, corner.Y);
        _card.CaptureMouse();
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (_drag is not null) Place();
    }

    private void EndDrag()
    {
        if (_drag is not { } held) return;
        (int x, int y) = Screens.Mouse;
        bool moved = Math.Abs(x - held.X) + Math.Abs(y - held.Y) > 3;
        Point corner = PointToScreen(new Point(ActualWidth, 0));
        _drag = null;
        if (!moved) return;
        (S.RecorderX, S.RecorderY) = (corner.X, corner.Y);
        _app.ApplySettings();
    }

    /// <summary>How loud the microphone is. Falls slowly, so short sounds can be seen.</summary>
    private sealed class LevelBar : Grid
    {
        private readonly Border _fill = new() { Height = 4, CornerRadius = new CornerRadius(2), Background = Theme.Brush("Accent"), HorizontalAlignment = HorizontalAlignment.Left };
        private double _shown;

        public LevelBar()
        {
            Width = Inside - 4;
            HorizontalAlignment = HorizontalAlignment.Left;
            Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Theme.Brush("Hover") });
            Children.Add(_fill);
        }

        public void Show(float level)
        {
            double loud = level <= 0 ? 0 : Math.Clamp(1 + 20 * Math.Log10(level) / 54, 0, 1); // the ear hears in decibels; 54 below full is near silence
            _shown = Math.Max(loud, _shown - 0.06);
            _fill.Width = _shown * Width;
        }
    }
}
