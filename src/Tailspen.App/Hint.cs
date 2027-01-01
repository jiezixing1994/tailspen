using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Tailspen.App;

/// <summary>A short confirmation beside the cursor, so hotkeys can be used without looking at the toolbar.</summary>
internal sealed class Hint : FloatingWindow
{
    // One fixed size, mostly see-through: resizing the window for every text can show it cut off for a moment.
    // Once open it stays open and only the note comes and goes, because showing a window again can flash its old picture.
    private const double WindowWidth = 460, WindowHeight = 44, FromMouse = 22;

    private readonly Border _note;
    private readonly TextBlock _text = Theme.Text("");
    private readonly Ellipse _dot = new() { Width = 10, Height = 10, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(1.2) };
    private readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(16) };

    public Hint() : base(clickThrough: true, hiddenFromStudents: true)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_dot);
        row.Children.Add(_text);
        SizeToContent = SizeToContent.Manual;
        (Width, Height) = (WindowWidth, WindowHeight);
        Content = _note = new Border
        {
            VerticalAlignment = VerticalAlignment.Top, Background = Theme.Brush("Panel"), BorderBrush = Theme.Brush("Line"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11), Padding = new Thickness(11, 6, 12, 6), Child = row,
        };
        _hide.Tick += (_, _) => Clear();
        _follow.Tick += (_, _) => Follow();
    }

    public void Tell(string text, uint color, TimeSpan? duration = null)
    {
        _text.Text = text;
        _dot.Fill = Theme.Ink(color);
        _dot.Stroke = Theme.Brush("Line");
        _note.Visibility = Visibility.Visible;
        if (!IsVisible) Show();
        Follow();
        Raise();
        _hide.Stop();
        _hide.Interval = duration ?? TimeSpan.FromSeconds(1.2);
        _hide.Start();
        _follow.Start();
    }

    /// <summary>Takes the note away at once, so nothing competes with a mark that is being drawn.</summary>
    public void Clear()
    {
        _hide.Stop();
        _follow.Stop();
        _note.Visibility = Visibility.Hidden;
    }

    /// <summary>Stays beside the mouse.</summary>
    private void Follow()
    {
        (int x, int y) = Screens.Mouse;
        // On the other side of the mouse where it would run off the monitor.
        Int32Rect m = Screens.At(x, y);
        double width = WindowWidth * Scale, height = WindowHeight * Scale;
        bool left = x + FromMouse + width > m.X + m.Width, above = y + FromMouse + height > m.Y + m.Height;
        _note.HorizontalAlignment = left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        MoveTo((int)(left ? x - FromMouse - width : x + FromMouse), (int)(above ? y - FromMouse - height : y + FromMouse));
    }
}

/// <summary>The bright ring that follows the mouse, so students can see where to look.</summary>
internal sealed class Halo : FloatingWindow
{
    private const double Size = 76;
    private readonly DispatcherTimer _follow = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(8) };
    private (int X, int Y) _last;

    public Halo() : base(clickThrough: true, hiddenFromStudents: false)
    {
        _follow.Tick += (_, _) => Follow(force: false);
    }

    /// <param name="color">Null turns it off.</param>
    public void Set(uint? color)
    {
        if (color is not { } rgb)
        {
            _follow.Stop();
            if (IsVisible) Hide();
            return;
        }
        Color c = Theme.Color(rgb);
        Content = new Ellipse
        {
            Width = Size, Height = Size, StrokeThickness = 4, Stroke = Theme.Ink(rgb),
            Fill = Theme.Frozen(new SolidColorBrush(Color.FromArgb(60, c.R, c.G, c.B))),
        };
        if (!IsVisible) Show();
        Follow(force: true);
        _follow.Start();
    }

    private void Follow(bool force)
    {
        (int X, int Y) mouse = Screens.Mouse;
        if (!force && mouse == _last) return;
        _last = mouse;
        int half = (int)(Size * Scale / 2);
        MoveTo(mouse.X - half, mouse.Y - half);
    }
}
