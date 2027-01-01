using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// The keys at a glance, as they are set right now. It opens by itself at the very first start, and later from the
/// toolbar, the tray or its key. It never takes the keyboard, so the keys on it can be tried while it is open.
/// </summary>
internal sealed class KeysCard : FloatingWindow
{
    private readonly Controller _app;
    private bool _welcome;
    private Point? _grip;
    private (int X, int Y)? _place; // where it was dragged to

    public KeysCard(Controller app) : base(clickThrough: false, hiddenFromStudents: true)
    {
        _app = app;
        Title = "tailspen keys";
        SizeChanged += (_, _) => Center();
        ContentRendered += (_, _) => Center();
        MouseLeftButtonDown += (_, e) => { _grip = e.GetPosition(this); CaptureMouse(); };
        MouseMove += (_, _) => Drag();
        MouseLeftButtonUp += (_, _) => ReleaseMouseCapture();
        LostMouseCapture += (_, _) => _grip = null;
    }

    /// <param name="welcome">The first start: says hello, and stays until the user closes it.</param>
    public void Open(bool welcome)
    {
        _welcome = welcome;
        _place = null;
        Border page = Page();
        Content = page;
        if (!IsVisible) Show();
        UpdateLayout();
        Center(); // onto the mouse's monitor first, for its scaling
        // With large Windows scaling a small screen can be lower than the card. Windows also cuts the window to
        // the screen, so the page tells its size itself.
        page.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = page.DesiredSize;
        Area screen = Screens.Free(Screens.At(Screens.Mouse.X, Screens.Mouse.Y));
        double fit = Math.Min(screen.Width / Scale / size.Width, screen.Height / Scale / size.Height);
        if (fit < 1) page.LayoutTransform = new ScaleTransform(fit, fit);
        UpdateLayout();
        Center();
        Raise();
    }

    public void Toggle()
    {
        if (IsVisible) Hide();
        else Open(welcome: false);
    }

    /// <summary>A mark was started. Trying the keys is the point of the first start, so the card stays then.</summary>
    public void MakeRoom()
    {
        if (IsVisible && !_welcome) Hide();
    }

    private Border Page()
    {
        var page = new StackPanel { Width = 800 };
        var head = new DockPanel();
        var close = new Button { Content = Icons.Show(Icons.Close, 18, Theme.Brush("Text")), Padding = new Thickness(7), Background = Brushes.Transparent, ToolTip = "Close", Focusable = false, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -6, -8, 0) };
        close.Click += (_, _) => Hide();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        var title = new StackPanel();
        title.Children.Add(Theme.Text(_welcome ? "Ready to draw" : "Keys", 21, strong: true));
        TextBlock line = Theme.Text(_welcome ? "Four moves are enough to start. Try them now, this card stays open." : "Every key can be changed in Settings.", 13, "Quiet");
        line.Margin = new Thickness(0, 3, 0, 0);
        title.Children.Add(line);
        head.Children.Add(title);
        page.Children.Add(head);

        var moves = new UniformGridRow { Margin = new Thickness(-5, 18, -5, 0) };
        moves.Children.Add(Move("Hold", Command.Draw, "Draw until you let go"));
        moves.Children.Add(Move("Tap", Command.Draw, "Keep drawing on. Tap again to stop"));
        moves.Children.Add(Move("Press", Command.Freeze, "Freeze the screen and draw on it"));
        moves.Children.Add(Move("Press", Command.Record, "Record a lesson with your voice"));
        page.Children.Add(moves);

        TextBlock more = Theme.Text("While you draw", 15, strong: true);
        more.Margin = new Thickness(0, 22, 0, 8);
        page.Children.Add(more);
        var columns = new UniformGridRow { Margin = new Thickness(0, 0, -26, 0) };
        columns.Children.Add(Column((Command.Pen, "Pen"), (Command.Highlighter, "Highlighter"), (Command.Area, "Area brush"), (Command.Arrow, "Arrow"), (Command.Line, "Line"), (Command.Box, "Box"), (Command.Ellipse, "Ellipse"), (Command.Screenshot, "Screenshot")));
        columns.Children.Add(Column((Command.GroundCircle, "Ground circle"), (Command.GroundPath, "Ground path"), (Command.Text, "Text"), (Command.Step, "Numbered steps"), (Command.Eraser, "Eraser"), (Command.Whiteboard, "Whiteboard"), (Command.Blackboard, "Blackboard"), (Command.FadeTime, "Fade time, then wheel")));
        columns.Children.Add(Column((Command.Undo, "Undo"), (Command.Redo, "Redo"), (Command.Clear, "Clear"), (Command.PreviousColor, "Previous color"), (Command.NextColor, "Next color"), (Command.FadeOnOff, "Fading on or off"), (Command.Leave, "Stop, or go back"), (Command.LastFrozen, "Last frozen drawing")));
        page.Children.Add(columns);

        var mouse = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        mouse.Children.Add(Tip("Wheel", "Size"));
        mouse.Children.Add(Tip("Right button", "Erase while held"));
        mouse.Children.Add(Tip("Shift", "Straight, square or round"));
        mouse.Children.Add(Tip($"{KeyOf(Command.Preset1)} to {KeyOf(Command.Preset5)}", "Your saved tools"));
        page.Children.Add(mouse);

        var foot = new DockPanel { Margin = new Thickness(0, 20, 0, 0) };
        var done = new Button { Content = Theme.Text(_welcome ? "Got it" : "Close", strong: true), Padding = new Thickness(22, 8, 22, 8), Focusable = false };
        done.Click += (_, _) => Hide();
        DockPanel.SetDock(done, Dock.Right);
        foot.Children.Add(done);
        foot.Children.Add(Theme.Text($"See this again with {KeyOf(Command.Help)} while drawing, or with the keyboard button on the toolbar.", 12, "Quiet"));
        page.Children.Add(foot);

        return new Border
        {
            Background = Theme.Brush("Panel"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(22), Padding = new Thickness(28, 24, 28, 24), Margin = new Thickness(8), Child = page,
        };
    }

    private string KeyOf(Command c) => _app.Settings.Keys[c].Name();

    private Border Move(string how, Command key, string what)
    {
        var all = new StackPanel();
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        TextBlock verb = Theme.Text(how, 12, "Quiet");
        verb.Margin = new Thickness(0, 0, 8, 0);
        top.Children.Add(verb);
        top.Children.Add(Cap(KeyOf(key), 15));
        all.Children.Add(top);
        TextBlock text = Theme.Text(what, 13);
        text.Margin = new Thickness(0, 10, 0, 0);
        all.Children.Add(text);
        return new Border { Background = Theme.Brush("Raised"), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 12, 12, 13), Margin = new Thickness(5, 0, 5, 0), Child = all };
    }

    private StackPanel Column(params (Command Key, string Name)[] rows)
    {
        var column = new StackPanel { Margin = new Thickness(0, 0, 26, 0) };
        foreach ((Command key, string name) in rows)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            Border cap = Cap(KeyOf(key), 12);
            DockPanel.SetDock(cap, Dock.Right);
            row.Children.Add(cap);
            row.Children.Add(Theme.Text(name));
            column.Children.Add(row);
        }
        return column;
    }

    private static StackPanel Tip(string key, string what)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 22, 0) };
        row.Children.Add(Cap(key, 12));
        TextBlock text = Theme.Text(what);
        text.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(text);
        return row;
    }

    private static Border Cap(string name, double size) => new()
    {
        Background = Theme.Brush("Pressed"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1, 1, 1, 2), CornerRadius = new CornerRadius(7),
        Padding = new Thickness(8, 2, 8, 2), MinWidth = 26, Child = new TextBlock { Text = name, FontSize = size, Foreground = Theme.Brush("Text"), HorizontalAlignment = HorizontalAlignment.Center },
    };

    private void Drag()
    {
        if (_grip is not { } grip) return;
        (int x, int y) = Screens.Mouse;
        _place = ((int)(x - grip.X * Scale), (int)(y - grip.Y * Scale));
        MoveTo(_place.Value.X, _place.Value.Y);
    }

    /// <summary>In the middle of the monitor with the mouse, until it is dragged.</summary>
    private void Center()
    {
        if (Handle == 0 || ActualWidth == 0 || _place is not null) return;
        Area screen = Screens.Free(Screens.At(Screens.Mouse.X, Screens.Mouse.Y));
        MoveTo((int)(screen.X + (screen.Width - ActualWidth * Scale) / 2), (int)(screen.Y + (screen.Height - ActualHeight * Scale) / 2));
    }

    /// <summary>Equal columns in one row.</summary>
    private sealed class UniformGridRow : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformGridRow() => Rows = 1;
    }
}
