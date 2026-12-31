using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// The toolbar. At the top edge it tucks away to a short line and comes back when the mouse reaches it.
/// Dragged anywhere else it stays open. Icons grow under the mouse without moving their neighbors.
/// </summary>
internal sealed class Toolbar : FloatingWindow
{
    private const double Tile = 38, BarHeight = 50, Grow = 0.42, Reach = 70;
    private const int SnapDistance = 24;
    private static readonly TimeSpan TuckAfter = TimeSpan.FromSeconds(0.9), FirstLook = TimeSpan.FromSeconds(6);

    /// <summary>How much of the top edge, around the line, opens a tucked toolbar.</summary>
    private const double RevealWidth = 320;

    private readonly Controller _app;
    private readonly Action _openSettings;
    private readonly List<Item> _items = [];
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
    private readonly Border _bar;
    private readonly Border _line;
    private readonly StackPanel _open = new();
    private readonly Grid _all = new();
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly Ellipse _colorDot = new() { Width = 18, Height = 18, StrokeThickness = 1.5, IsHitTestVisible = false };
    private OptionsPanel? _options;
    private TimeSpan _keepOpenUntil;
    private (int X, int Y)? _dragFrom;
    private (int X, int Y) _dragPlace;
    private bool _dragged;
    private Tool _lastShape = Tool.Box;

    private sealed record Item(Border Face, FrameworkElement? Icon, Func<bool> IsOn, Func<bool> IsEnabled, Ellipse? InkDot);

    public Toolbar(Controller app, Action openSettings) : base(clickThrough: false, hiddenFromStudents: true)
    {
        _app = app;
        _openSettings = openSettings;
        Title = "tailspen toolbar";

        _bar = new Border
        {
            Height = BarHeight, Padding = new Thickness(5), CornerRadius = new CornerRadius(18), Background = Theme.Brush("Panel"),
            BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1), Child = _row, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(14, 10, 14, 18), // room for icons that grow past the bar
        };
        _line = new Border
        {
            Width = 88, Height = 14, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            Child = new Border { Width = 44, Height = 4, CornerRadius = new CornerRadius(2), Background = Theme.Brush("Quiet"), BorderBrush = Theme.Brush("Page"), Margin = new Thickness(0, 3, 0, 0), VerticalAlignment = VerticalAlignment.Top },
        };

        AddTools();
        _open.Children.Add(_bar);
        _all.Children.Add(_open);
        _all.Children.Add(_line);
        Content = _all;

        _bar.MouseMove += (_, e) => GrowNear(e.GetPosition(_row).X);
        _bar.MouseLeave += (_, _) => GrowNear(null);
        _bar.MouseLeftButtonDown += StartDrag;
        _bar.MouseMove += Drag;
        _bar.MouseLeftButtonUp += EndDrag;
        SizeChanged += (_, _) => Place();
        ContentRendered += (_, _) => Place(); // the first size can arrive before the window can be moved
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        _watch.Tick += (_, _) => WatchMouse();
        IsVisibleChanged += (_, _) => _watch.IsEnabled = IsVisible;

        _app.Refreshed += Refresh;
        _app.RaiseToolbar = Raise;
        _keepOpenUntil = _app.Now + FirstLook;
        Refresh();
    }

    public static Geometry IconOf(Tool tool) => tool switch
    {
        Tool.Pen => Icons.Pen, Tool.Highlighter => Icons.Highlighter, Tool.Area => Icons.Area, Tool.Arrow => Icons.Arrow, Tool.Line => Icons.Line,
        Tool.Box => Icons.Box, Tool.Ellipse => Icons.Ellipse, Tool.Text => Icons.Text, Tool.Step => Icons.Step, _ => Icons.Eraser,
    };

    // --- Contents

    private void AddTools()
    {
        InkSession s = _app.Session;
        Button(Icons.Cursor, "Cursor", Command.Leave, () => s.SetDrawing(false, _app.Now), () => !s.IsDrawing);
        Gap();
        AddTool(Tool.Pen, Command.Pen);
        AddTool(Tool.Highlighter, Command.Highlighter);
        AddTool(Tool.Area, Command.Area);
        AddTool(Tool.Arrow, Command.Arrow);
        Button(Icons.Shapes, "Shapes", Command.Box, () => PickTool(_lastShape, IsShape(_app.Tools.Tool)), () => s.IsDrawing && IsShape(_app.Tools.Tool), ink: true);
        AddTool(Tool.Text, Command.Text);
        AddTool(Tool.Step, Command.Step);
        AddTool(Tool.Eraser, Command.Eraser);
        Gap();
        Button(null, "Color and look", Command.NextColor, ToggleOptions, () => _options is not null);
        Button(Icons.Timer, "Fading ink", Command.FadeOnOff, () => _app.Tools.SetFade(!_app.Settings.Fade), () => _app.Settings.Fade);
        Gap();
        Button(Icons.Undo, "Undo", Command.Undo, () => s.Undo(_app.Now), () => false);
        Button(Icons.Redo, "Redo", Command.Redo, () => s.Redo(_app.Now), () => false);
        Gap(8);
        Button(Icons.Clear, "Clear", Command.Clear, () => s.Clear(_app.Now), () => false, enabled: () => s.Document.Strokes.Count > 0);
        Gap();
        Button(Icons.Freeze, "Freeze the screen", Command.Freeze, () => _app.Run(Command.Freeze), () => s.HasFrozenScreen);
        Button(Icons.Board, "Whiteboard. Right-click for the blackboard", Command.Whiteboard, () => _app.Run(Command.Whiteboard), () => s.Surface == Surface.Board,
            right: () => _app.Run(Command.Blackboard));
        Button(Icons.Camera, "Screenshot", Command.Screenshot, () => _app.Run(Command.Screenshot), () => false);
        Gap();
        Button(Icons.Settings, "Settings", null, _openSettings, () => false);
    }

    private static bool IsShape(Tool tool) => tool is Tool.Line or Tool.Box or Tool.Ellipse;

    private void AddTool(Tool tool, Command key) =>
        Button(IconOf(tool), tool.Name(), key, () => PickTool(tool, _app.Tools.Tool == tool), () => _app.Session.IsDrawing && _app.Tools.Tool == tool, ink: tool != Tool.Eraser);

    /// <summary>First click picks the tool, a click on the tool in use shows its options.</summary>
    private void PickTool(Tool tool, bool already)
    {
        if (already && _app.Session.IsDrawing) ToggleOptions();
        else _app.Use(already ? _app.Tools.Tool : tool);
    }

    private void Button(Geometry? icon, string name, Command? key, Action click, Func<bool> isOn, Func<bool>? enabled = null, bool ink = false, Action? right = null)
    {
        var content = new Grid();
        FrameworkElement? picture = icon is null ? null : Icons.Show(icon);
        content.Children.Add((UIElement?)picture ?? _colorDot);
        Ellipse? dot = null;
        if (ink)
        {
            dot = new Ellipse { Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 4, 4), Stroke = Theme.Brush("Pressed"), StrokeThickness = 1, IsHitTestVisible = false };
            content.Children.Add(dot);
        }
        var face = new Border
        {
            Width = Tile, Height = Tile, Margin = new Thickness(1, 0, 1, 0), CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Child = content,
            Cursor = Cursors.Hand, RenderTransformOrigin = new Point(0.5, 0), RenderTransform = new ScaleTransform(1, 1),
        };
        ToolTipService.SetInitialShowDelay(face, 700);
        face.ToolTipOpening += (_, _) => face.ToolTip = key is { } k ? $"{name}  ({_app.Settings.Keys[k].Name()})" : name;
        face.ToolTip = name;
        face.MouseEnter += (_, _) => Refresh();
        face.MouseLeave += (_, _) => Refresh();
        // Acts on release, so the bar can also be dragged by its buttons.
        face.MouseLeftButtonUp += (_, e) => { if (!_dragged && (enabled?.Invoke() ?? true)) click(); };
        if (right is not null) face.MouseRightButtonUp += (_, _) => right();
        _row.Children.Add(face);
        _items.Add(new Item(face, picture, isOn, enabled ?? (() => true), dot));
    }

    private void Gap(double width = 13) => _row.Children.Add(width < 10
        ? new Border { Width = width }
        : new Border { Width = 1, Height = 22, Margin = new Thickness((width - 1) / 2, 8, (width - 1) / 2, 0), VerticalAlignment = VerticalAlignment.Top, Background = Theme.Brush("Line") });

    private void Refresh()
    {
        if (_app.Settings.GhostMode)
        {
            if (IsVisible) Hide();
            _watch.Stop();
            return;
        }
        if (!IsVisible)
        {
            Show();
            Untuck();
        }
        if (IsShape(_app.Tools.Tool)) _lastShape = _app.Tools.Tool;
        _colorDot.Fill = Theme.Ink(_app.Settings.Color);
        _colorDot.Stroke = Theme.Brush("Quiet");
        foreach (Item i in _items)
        {
            bool on = i.IsOn(), hover = i.Face.IsMouseOver;
            i.Face.Background = on ? Theme.Brush("Pressed") : hover ? Theme.Brush("Hover") : Brushes.Transparent;
            i.Face.BorderBrush = Theme.Brush("Line");
            i.Face.BorderThickness = new Thickness(on ? 1 : 0);
            i.Face.Opacity = i.IsEnabled() ? 1 : 0.36;
            if (i.Icon is not null) Icons.Tint(i.Icon, Theme.Brush(on || hover ? "Text" : "Quiet"));
            if (i.InkDot is not null)
            {
                i.InkDot.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                i.InkDot.Fill = Theme.Ink(_app.Settings.Color);
            }
        }
        _options?.Refresh();
    }

    /// <summary>Icons near the mouse grow downward. Nothing is laid out again, so nothing shifts.</summary>
    private void GrowNear(double? mouse)
    {
        foreach (Item i in _items)
        {
            // The middle stays put while a tile is scaled, so it can be measured at any time.
            double middle = i.Face.TransformToAncestor(_row).Transform(new Point(Tile / 2, 0)).X;
            double near = mouse is { } x ? Math.Max(0, 1 - Math.Abs(x - middle) / Reach) : 0;
            var scale = (ScaleTransform)i.Face.RenderTransform;
            scale.ScaleX = scale.ScaleY = 1 + Grow * near * near;
            Panel.SetZIndex(i.Face, near > 0.5 ? 2 : near > 0 ? 1 : 0);
        }
    }

    private void ToggleOptions()
    {
        if (_options is null)
        {
            _options = new OptionsPanel(_app) { Margin = new Thickness(14, 0, 14, 14) };
            _open.Children.Add(_options);
        }
        else
        {
            _open.Children.Remove(_options);
            _options = null;
        }
        Refresh();
    }

    // --- Tucking away

    private bool AtTopEdge => _app.Settings.ToolbarY is null;
    private bool IsTucked => _line.Visibility == Visibility.Visible;

    private void Untuck()
    {
        _line.Visibility = Visibility.Collapsed;
        _open.Visibility = Visibility.Visible;
        _keepOpenUntil = _app.Now + TimeSpan.FromTicks(Math.Max(TuckAfter.Ticks, (_keepOpenUntil - _app.Now).Ticks));
    }

    /// <summary>
    /// Asks where the mouse is instead of waiting for mouse events: Windows sends the mouse through
    /// see-through pixels, so a tucked toolbar would only notice a direct hit on its thin line.
    /// </summary>
    private void WatchMouse()
    {
        if (!IsTucked)
        {
            TuckIfIdle();
            return;
        }
        (int x, int y) = Screens.Mouse;
        Point p = PointFromScreen(new Point(x, y));
        if (p.Y is >= 0 and < 3 && Math.Abs(p.X - ActualWidth / 2) < RevealWidth / 2) Untuck();
    }

    private void TuckIfIdle()
    {
        (int x, int y) = Screens.Mouse;
        Point p = PointFromScreen(new Point(x, y));
        bool over = p.X >= 0 && p.X <= ActualWidth && p.Y >= -20 && p.Y <= ActualHeight;
        if (over || _options is not null || !AtTopEdge || !_app.Settings.TuckToolbar || _dragFrom is not null)
        {
            _keepOpenUntil = TimeSpan.FromTicks(Math.Max(_keepOpenUntil.Ticks, (_app.Now + TuckAfter).Ticks));
            return;
        }
        if (_app.Now < _keepOpenUntil) return;
        GrowNear(null);
        _open.Visibility = Visibility.Hidden; // keeps its room, so the window does not resize or jump
        _line.Visibility = Visibility.Visible;
    }

    // --- Place

    /// <summary>
    /// The saved place is the middle of the top side, in physical pixels, so the toolbar grows evenly when
    /// options open. No saved height means it sits at the top edge.
    /// </summary>
    private void Place()
    {
        if (Handle == 0 || ActualWidth == 0) return;
        Int32Rect first = Screens.All()[0];
        double middle = _app.Settings.ToolbarX ?? first.X + first.Width / 2.0;
        double top = _app.Settings.ToolbarY ?? first.Y;
        // A monitor may have gone since the place was saved.
        Int32Rect m = Screens.At((int)middle, (int)top + 5);
        double width = ActualWidth * Scale;
        if (AtTopEdge) top = m.Y;
        double left = Math.Clamp(middle - width / 2, m.X, Math.Max(m.X, m.X + m.Width - width));
        top = Math.Clamp(top, m.Y, m.Y + m.Height - BarHeight * Scale);
        MoveTo((int)left, (int)top);
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        _dragged = false;
        _dragFrom = Screens.Mouse;
        Point corner = PointToScreen(new Point(0, 0));
        _dragPlace = ((int)corner.X, (int)corner.Y);
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (_dragFrom is not { } from) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragFrom = null;
            return;
        }
        (int x, int y) = Screens.Mouse;
        if (!_dragged && Math.Abs(x - from.X) + Math.Abs(y - from.Y) < 8) return;
        if (!_dragged)
        {
            _dragged = true;
            _bar.CaptureMouse();
        }
        MoveTo(_dragPlace.X + x - from.X, _dragPlace.Y + y - from.Y);
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        _dragFrom = null;
        if (!_dragged) return;
        _bar.ReleaseMouseCapture();
        Point corner = PointToScreen(new Point(0, 0));
        Int32Rect m = Screens.At(Screens.Mouse.X, Screens.Mouse.Y);
        _app.Settings.ToolbarX = corner.X + ActualWidth * Scale / 2;
        _app.Settings.ToolbarY = corner.Y - m.Y < SnapDistance ? null : corner.Y;
        _app.ApplySettings();
        Place();
    }

    /// <summary>For pictures in the documentation: open, with or without the options.</summary>
    internal void Pose(bool options)
    {
        Untuck();
        _keepOpenUntil = _app.Now + TimeSpan.FromMinutes(5);
        if (options != _options is not null) ToggleOptions();
    }
}
