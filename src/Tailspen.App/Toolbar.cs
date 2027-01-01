using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// The toolbar. It sits at any screen edge, upright at the left and right, and tucks away there to a short
/// line until the mouse reaches it. Dropped in the middle of the screen it stays open. Icons grow under the
/// mouse without moving their neighbors.
/// </summary>
internal sealed class Toolbar : FloatingWindow
{
    private const double Tile = 38, BarDepth = 50, Grow = 0.42, Reach = 70;
    private const double BackRoom = 10, FrontRoom = 18, EndRoom = 14; // around the bar; icons grow into the front

    /// <summary>A bar dragged with the mouse this close to an edge snaps to it.</summary>
    private const double SnapDistance = 60;
    private static readonly TimeSpan TuckAfter = TimeSpan.FromSeconds(0.9), FirstLook = TimeSpan.FromSeconds(6), CloseOptionsAfter = TimeSpan.FromSeconds(4);

    /// <summary>How much of the screen edge, around the line, opens a tucked toolbar.</summary>
    private const double RevealLength = 320;

    private readonly Controller _app;
    private readonly Action _openSettings;
    private readonly List<Item> _items = [];
    private readonly StackPanel _row = new();
    private readonly List<(Border Mark, double Room)> _gaps = [];
    private readonly Border _bar;
    private readonly Border _line = new()
    {
        CornerRadius = new CornerRadius(2), Background = Theme.Brush("Quiet"), Margin = new Thickness(3), Visibility = Visibility.Collapsed, IsHitTestVisible = false,
    };
    private readonly StackPanel _open = new();
    private readonly Grid _all = new();
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly Ellipse _colorDot = new() { Width = 18, Height = 18, StrokeThickness = 1.5, IsHitTestVisible = false };
    private OptionsPanel? _options;
    private TimeSpan _keepOpenUntil, _mouseLeft;
    private int _waiting; // how many looks in a row found the mouse at the edge
    private (int X, int Y)? _dragFrom;
    private InkPoint _grip;             // from the middle of the bar to where the mouse holds it
    private InkPoint? _dragCenter;
    private DockEdge? _dragEdge;
    private (DockEdge Back, double Fit)? _shaped;
    private bool _dragged;
    private Tool _lastShape = Tool.Box, _lastZone = Tool.GroundCircle;

    private sealed record Item(Border Face, FrameworkElement? Icon, Func<bool> IsOn, Func<bool> IsEnabled, Ellipse? InkDot, bool ForReplay, Command? Key);

    public Toolbar(Controller app, Action openSettings) : base(clickThrough: false, hiddenFromStudents: true)
    {
        _app = app;
        _openSettings = openSettings;
        Title = "tailspen toolbar";

        _bar = new Border
        {
            Padding = new Thickness(5), CornerRadius = new CornerRadius(18), Background = Theme.Brush("Panel"),
            BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1), Child = _row,
        };
        AddTools();
        _open.Children.Add(_bar);
        _all.Children.Add(_open);
        _all.Children.Add(_line);
        Content = _all;

        _bar.MouseMove += (_, e) => GrowNear(e.GetPosition(_row));
        _bar.MouseLeave += (_, _) => GrowNear(null);
        _bar.MouseLeftButtonDown += StartDrag;
        _bar.MouseMove += Drag;
        _bar.MouseLeftButtonUp += EndDrag;
        _bar.LostMouseCapture += (_, _) => StopDrag();
        SizeChanged += (_, _) => Place();
        ContentRendered += (_, _) => Place(); // the first size can arrive before the window can be moved
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        _watch.Tick += (_, _) => WatchMouse();
        IsVisibleChanged += (_, _) => _watch.IsEnabled = IsVisible;

        _app.Refreshed += Refresh;
        _app.ScreensReset += Place;
        _app.RaiseToolbar = Raise;
        _app.MouseIsOnToolbar = () => IsVisible && !IsTucked && MouseIsNear(0);
        _app.CloseOptions = () =>
        {
            if (_options is null || !IsVisible) return false;
            ToggleOptions();
            return true;
        };
        _keepOpenUntil = _app.Now + FirstLook;
        Refresh();
    }

    public static Geometry IconOf(Tool tool) => tool switch
    {
        Tool.Pen => Icons.Pen, Tool.Highlighter => Icons.Highlighter, Tool.Area => Icons.Area, Tool.Arrow => Icons.Arrow, Tool.Line => Icons.Line,
        Tool.Box => Icons.Box, Tool.Ellipse => Icons.Ellipse,
        Tool.GroundCircle => Icons.GroundCircle, Tool.GroundPath => Icons.GroundPath, Tool.Text => Icons.Text, Tool.Step => Icons.Step, _ => Icons.Eraser,
    };

    // --- Contents

    private void AddTools()
    {
        InkSession s = _app.Session;
        Button(Icons.Cursor, "Cursor", Command.Leave, _app.StopDrawing, () => !s.IsDrawing);
        Gap();
        AddTool(Tool.Pen, Command.Pen);
        AddTool(Tool.Highlighter, Command.Highlighter);
        AddTool(Tool.Area, Command.Area);
        AddTool(Tool.Arrow, Command.Arrow);
        Button(Icons.Shapes, "Shapes", Command.Box, () => PickTool(_lastShape, IsShape(_app.Tools.Tool)), () => s.IsDrawing && IsShape(_app.Tools.Tool), ink: true);
        Button(Icons.GroundCircle, "Ground zones", Command.GroundCircle, () => PickTool(_lastZone, _app.Tools.Tool.IsOnGround()), () => s.IsDrawing && _app.Tools.Tool.IsOnGround(), ink: true);
        AddTool(Tool.Text, Command.Text);
        AddTool(Tool.Step, Command.Step);
        AddTool(Tool.Eraser, Command.Eraser);
        Gap();
        Button(null, "Color and look", Command.NextColor, ToggleOptions, () => _options is not null);
        Button(Icons.Timer, "Fading ink", Command.FadeOnOff, () => _app.Tools.SetFade(!_app.Settings.Fade), () => _app.Settings.Fade);
        // Only there while a replay or video is open.
        Button(Icons.Previous, "Go to the previous drawing", Command.PreviousDrawing, () => _app.Run(Command.PreviousDrawing), () => false, forReplay: true);
        Button(Icons.Replay, "Keep drawings with their moment", Command.KeepWithReplay, () => _app.Run(Command.KeepWithReplay), () => _app.Replay.IsKeeping, forReplay: true);
        Button(Icons.Next, "Go to the next drawing", Command.NextDrawing, () => _app.Run(Command.NextDrawing), () => false, forReplay: true);
        Gap();
        Button(Icons.Undo, "Undo", Command.Undo, _app.Undo, () => false);
        Button(Icons.Redo, "Redo", Command.Redo, () => s.Redo(_app.Now), () => false);
        Gap(8);
        Button(Icons.Clear, "Clear", Command.Clear, () => s.Clear(_app.Now), () => false, enabled: () => s.Document.Strokes.Count > 0);
        Gap();
        Button(Icons.Freeze, "Freeze the screen. Right-click for the last drawing", Command.Freeze, () => _app.Run(Command.Freeze), () => s.HasFrozenScreen,
            right: () => _app.Run(Command.LastFrozen));
        Button(Icons.Board, "Whiteboard. Right-click for the blackboard", Command.Whiteboard, () => _app.Run(Command.Whiteboard), () => s.Surface == Surface.Board,
            right: () => _app.Run(Command.Blackboard));
        Button(Icons.Camera, "Screenshot", Command.Screenshot, () => _app.Run(Command.Screenshot), () => false);
        Button(Icons.Record, "Record a lesson", Command.Record, _app.Lessons.Toggle, () => _app.Lessons.IsVisible);
        Gap();
        Button(Icons.Keys, "Keys", Command.Help, _app.Keys.Toggle, () => _app.Keys.IsVisible);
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

    private void Button(Geometry? icon, string name, Command? key, Action click, Func<bool> isOn, Func<bool>? enabled = null, bool ink = false, Action? right = null, bool forReplay = false)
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
            Width = Tile, Height = Tile, CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Child = content,
            Cursor = Cursors.Hand, RenderTransform = new ScaleTransform(1, 1),
        };
        ToolTipService.SetInitialShowDelay(face, 450);
        face.ToolTipOpening += (_, _) => face.ToolTip = key is { } k ? $"{name}  ({_app.Settings.Keys[k].Name()})" : name;
        face.ToolTip = name;
        face.MouseEnter += (_, _) => Refresh();
        face.MouseLeave += (_, _) => Refresh();
        // Acts on release, so the bar can also be dragged by its buttons.
        face.MouseLeftButtonUp += (_, e) => { if (!_dragged && (enabled?.Invoke() ?? true)) click(); };
        if (right is not null) face.MouseRightButtonUp += (_, _) => right();
        _row.Children.Add(face);
        _items.Add(new Item(face, picture, isOn, enabled ?? (() => true), dot, forReplay, key));
    }

    /// <param name="room">Below 10 it is only a space, without a line in it.</param>
    private void Gap(double room = 13)
    {
        var mark = new Border { Background = room < 10 ? Brushes.Transparent : Theme.Brush("Line") };
        _gaps.Add((mark, room));
        _row.Children.Add(mark);
    }

    /// <summary>Lays everything out for the edge the bar turns its back to.</summary>
    /// <param name="fit">Below 1 the bar is drawn smaller, because the screen is shorter than the bar.</param>
    private void Shape(DockEdge back, double fit)
    {
        if (_shaped == (back, fit)) return;
        if (IsTucked && _shaped?.Back != back) Untuck(); // show where it went
        _shaped = (back, fit);
        GrowNear(null);
        bool upright = back.IsUpright();
        _row.Orientation = upright ? Orientation.Vertical : Orientation.Horizontal;
        (_bar.Width, _bar.Height) = upright ? (BarDepth, double.NaN) : (double.NaN, BarDepth);
        _bar.HorizontalAlignment = upright ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        _bar.VerticalAlignment = upright ? VerticalAlignment.Center : VerticalAlignment.Top;
        _bar.LayoutTransform = new ScaleTransform(fit, fit);
        _bar.Margin = Around(back, BackRoom, FrontRoom, EndRoom);
        foreach (Item i in _items)
        {
            i.Face.Margin = upright ? new Thickness(0, 1, 0, 1) : new Thickness(1, 0, 1, 0);
            i.Face.RenderTransformOrigin = back switch
            {
                DockEdge.Top => new(0.5, 0), DockEdge.Bottom => new(0.5, 1), DockEdge.Left => new(0, 0.5), _ => new(1, 0.5),
            };
        }
        foreach ((Border mark, double room) in _gaps)
        {
            (mark.Width, mark.Height) = upright ? (22, 1) : (1, 22);
            double half = (room - 1) / 2;
            mark.Margin = upright ? new Thickness(0, half, 0, half) : new Thickness(half, 0, half, 0);
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            mark.VerticalAlignment = VerticalAlignment.Center;
        }
        (_line.Width, _line.Height) = upright ? (4, 44) : (44, 4);
        _line.HorizontalAlignment = back switch { DockEdge.Left => HorizontalAlignment.Left, DockEdge.Right => HorizontalAlignment.Right, _ => HorizontalAlignment.Center };
        _line.VerticalAlignment = back switch { DockEdge.Top => VerticalAlignment.Top, DockEdge.Bottom => VerticalAlignment.Bottom, _ => VerticalAlignment.Center };
        _open.Orientation = upright ? Orientation.Horizontal : Orientation.Vertical;
        ShowOptions();
    }

    /// <summary>The bar lies at its back edge and the options in front of it.</summary>
    private void ShowOptions()
    {
        DockEdge back = _shaped?.Back ?? DockEdge.Top;
        _open.Children.Clear();
        _open.Children.Add(_bar);
        if (_options is null) return;
        _options.Margin = Around(back, 0, EndRoom, EndRoom);
        _options.VerticalAlignment = back.IsUpright() ? VerticalAlignment.Center : VerticalAlignment.Top;
        _options.HorizontalAlignment = HorizontalAlignment.Center;
        _open.Children.Insert(back is DockEdge.Top or DockEdge.Left ? 1 : 0, _options);
    }

    private static Thickness Around(DockEdge back, double behind, double front, double ends) => back switch
    {
        DockEdge.Top => new(ends, behind, ends, front),
        DockEdge.Bottom => new(ends, front, ends, behind),
        DockEdge.Left => new(behind, ends, front, ends),
        _ => new(front, ends, behind, ends),
    };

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
        if (_app.Tools.Tool.IsOnGround()) _lastZone = _app.Tools.Tool;
        _colorDot.Fill = Theme.Ink(_app.Settings.Color);
        _colorDot.Stroke = Theme.Brush("Quiet");
        foreach (Item i in _items)
        {
            i.Face.Visibility = !i.ForReplay || _app.Replay.IsConnected ? Visibility.Visible : Visibility.Collapsed;
            bool on = i.IsOn(), hover = i.Face.IsMouseOver;
            i.Face.Background = on ? Theme.Brush("Pressed") : hover ? Theme.Brush("Hover") : Brushes.Transparent;
            i.Face.BorderBrush = Theme.Brush("Line");
            i.Face.BorderThickness = new Thickness(on ? 1 : 0);
            i.Face.Opacity = i.IsEnabled() ? 1 : 0.36;
            if (i.Icon is not null) Icons.Tint(i.Icon, Theme.Brush(i.Key == Command.Record && _app.Lessons.IsRecording ? "Recording" : on || hover ? "Text" : "Quiet"));
            if (i.InkDot is not null)
            {
                i.InkDot.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                i.InkDot.Fill = Theme.Ink(_app.Settings.Color);
            }
        }
        _options?.Refresh();
        Place(); // the settings may have moved it
    }

    /// <summary>Icons near the mouse grow away from the screen edge. Nothing is laid out again, so nothing shifts.</summary>
    private void GrowNear(Point? mouse)
    {
        bool upright = _shaped?.Back.IsUpright() ?? false;
        foreach (Item i in _items.Where(i => i.Face.Visibility == Visibility.Visible))
        {
            double near = 0;
            if (mouse is { } p)
            {
                // Scaling leaves the middle of the back edge in place, so that can be measured at any time.
                Point middle = i.Face.TransformToAncestor(_row).Transform(new Point(i.Face.RenderTransformOrigin.X * Tile, i.Face.RenderTransformOrigin.Y * Tile));
                near = Math.Max(0, 1 - Math.Abs(upright ? p.Y - middle.Y : p.X - middle.X) / Reach);
            }
            var scale = (ScaleTransform)i.Face.RenderTransform;
            scale.ScaleX = scale.ScaleY = 1 + Grow * near * near;
            Panel.SetZIndex(i.Face, near > 0.5 ? 2 : near > 0 ? 1 : 0);
        }
    }

    private void ToggleOptions()
    {
        _options = _options is null ? new OptionsPanel(_app) : null;
        _mouseLeft = _app.Now;
        ShowOptions();
        Refresh();
    }

    // --- Tucking away

    private bool _posed; // for pictures: nothing closes by itself
    private bool AtEdge => _app.Settings.Dock is not null;
    private bool IsTucked => _line.Visibility == Visibility.Visible;

    private void Untuck()
    {
        _line.Visibility = Visibility.Collapsed;
        if (_open.Visibility != Visibility.Visible)
        {
            _open.Visibility = Visibility.Visible;
            _open.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        }
        Raise();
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
        Int32Rect m = Screens.At(x, y);
        Point p = PointFromScreen(new Point(x, y));
        if (_shaped is not { } shape) return;
        (double depth, double along) = shape.Back switch
        {
            DockEdge.Top => (p.Y, p.X - ActualWidth / 2),
            DockEdge.Bottom => (ActualHeight - p.Y, p.X - ActualWidth / 2),
            DockEdge.Left => (p.X, p.Y - ActualHeight / 2),
            _ => (ActualWidth - p.X, p.Y - ActualHeight / 2),
        };
        // Dragging a window or the video's time bar up here is not a wish for tools, and neither is a mark that ends here.
        if (IsPressed(Native.VK_LBUTTON) || IsPressed(Native.VK_RBUTTON))
        {
            _waiting = 0;
            return;
        }
        // Beside a taskbar or another monitor nothing stops the mouse, so the whole line has to react.
        bool wall = Screens.Free(m) == new Area(m.X, m.Y, m.Width, m.Height) && !Screens.HasNeighbor(m, shape.Back);
        double reach = wall ? 3 : 9;
        bool drawing = _app.Session.IsDrawing;
        // While drawing nothing else up here wants the mouse, so the whole bar opens it, after a short rest.
        double length = drawing ? Math.Max(RevealLength, shape.Back.IsUpright() ? _bar.ActualHeight : _bar.ActualWidth) : RevealLength;
        bool there = depth >= 0 && depth <= reach && Math.Abs(along) < length / 2;
        _waiting = there ? _waiting + 1 : 0;
        if (_waiting >= (drawing ? 2 : 1)) Untuck();
    }

    private static bool IsPressed(int button) => (Native.GetAsyncKeyState(button) & 0x8000) != 0;

    /// <param name="room">How far around the window still counts.</param>
    private bool MouseIsNear(double room)
    {
        (int x, int y) = Screens.Mouse;
        Point p = PointFromScreen(new Point(x, y));
        return p.X >= -room && p.X <= ActualWidth + room && p.Y >= -room && p.Y <= ActualHeight + room;
    }

    /// <summary>Opens it even in Ghost Mode, for someone who looks for it.</summary>
    public void Summon()
    {
        if (_app.Settings.GhostMode)
        {
            _app.Settings.GhostMode = false;
            _app.ApplySettings();
        }
        _keepOpenUntil = _app.Now + FirstLook;
        if (IsTucked) Untuck();
        Raise();
    }

    private void TuckIfIdle()
    {
        bool over = MouseIsNear(20) || IsPressed(Native.VK_LBUTTON) || IsPressed(Native.VK_RBUTTON); // a slider held from outside, or a mark
        if (over) _mouseLeft = _app.Now;
        else if (!_posed && _options is not null && _app.Now - _mouseLeft > CloseOptionsAfter) ToggleOptions();
        if (over || _options is not null || !AtEdge || !_app.Settings.TuckToolbar || _dragFrom is not null)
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

    /// <summary>Puts the bar where the settings say, or where the mouse holds it.</summary>
    private void Place()
    {
        if (Handle == 0) return;
        Settings now = _app.Settings;
        bool dragged = _dragCenter is not null;
        // A monitor may have gone since the place was saved. Then this gives the first one.
        Int32Rect monitor = dragged ? Screens.At(Screens.Mouse.X, Screens.Mouse.Y)
            : now is { DockX: { } sx, DockY: { } sy } ? Screens.At((int)sx, (int)sy) : Screens.All()[0];
        Area screen = Screens.Free(monitor);
        InkPoint center = _dragCenter ?? (now is { DockX: { } x, DockY: { } y } ? new(x, y) : new(screen.X + screen.Width / 2, screen.Y + screen.Height / 2));
        DockEdge? edge = dragged ? _dragEdge : now.Dock;
        DockEdge back = Docking.Back(edge, now.IsDockUpright, center, screen);

        double full = _items.Count(i => i.Face.Visibility == Visibility.Visible) * (Tile + 2) + _gaps.Sum(g => g.Room) + 12 + 2 * EndRoom;
        double fit = Math.Min(1, (back.IsUpright() ? screen.Height : screen.Width) / Scale / full);
        Shape(back, fit);
        UpdateLayout();
        if (ActualWidth == 0) return;
        double depth = (BackRoom + BarDepth * fit / 2) * Scale;
        InkPoint corner = Docking.Corner(back, edge is not null, center, depth, ActualWidth * Scale, ActualHeight * Scale, screen);
        MoveTo((int)corner.X, (int)corner.Y);
    }

    private InkPoint BarCenter
    {
        get
        {
            Point p = _bar.PointToScreen(new Point(_bar.ActualWidth / 2, _bar.ActualHeight / 2));
            return new(p.X, p.Y);
        }
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        _dragged = false;
        _dragFrom = Screens.Mouse;
        InkPoint middle = BarCenter;
        _grip = new(_dragFrom.Value.X - middle.X, _dragFrom.Value.Y - middle.Y);
        // At once, or a quick drag would leave the bar behind. SubTree lets the buttons still see their clicks.
        Mouse.Capture(_bar, CaptureMode.SubTree);
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (_dragFrom is not { } from) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            StopDrag();
            return;
        }
        (int x, int y) = Screens.Mouse;
        if (!_dragged && Math.Abs(x - from.X) + Math.Abs(y - from.Y) < 8) return;
        if (!_dragged)
        {
            _dragged = true;
            if (_options is not null) ToggleOptions();
        }
        bool wasUpright = _app.Settings.IsDockUpright;
        _dragEdge = Docking.EdgeNear(new(x, y), Screens.Free(Screens.At(x, y)), SnapDistance * Scale);
        // Away from the edges it keeps the direction it had last.
        _app.Settings.DockUpright = _dragEdge?.IsUpright() ?? wasUpright;
        _app.Settings.Dock = _dragEdge;
        if (_app.Settings.IsDockUpright != wasUpright) _grip = new(0, 0); // turned: hold it by the middle
        _dragCenter = new(x - _grip.X, y - _grip.Y);
        Place();
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        StopDrag();
        _bar.ReleaseMouseCapture();
    }

    /// <summary>Keeps the place it was dragged to. Also runs if Windows took the mouse away mid-drag.</summary>
    private void StopDrag()
    {
        _dragFrom = null;
        if (_dragCenter is null) return;
        _dragCenter = null;
        _app.Settings.DockAt(BarCenter);
        _app.ApplySettings();
    }

    /// <summary>For pictures in the documentation: open, with or without the options.</summary>
    internal void Pose(bool options)
    {
        Untuck();
        _keepOpenUntil = _app.Now + TimeSpan.FromMinutes(5);
        _posed = true;
        if (options != _options is not null) ToggleOptions();
    }
}
