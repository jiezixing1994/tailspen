using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Tailspen.App;

/// <summary>Picks any color: a square for strength and brightness, a strip for hue.</summary>
internal sealed class ColorPicker : StackPanel
{
    private const double SquareWidth = 210, SquareHeight = 120, StripWidth = 16;

    private readonly Canvas _square = new() { Width = SquareWidth, Height = SquareHeight, ClipToBounds = true, Cursor = Cursors.Cross };
    private readonly Canvas _strip = new() { Width = StripWidth, Height = SquareHeight, Margin = new Thickness(10, 0, 0, 0), Cursor = Cursors.Cross };
    private readonly Rectangle _hueFill = new() { Width = SquareWidth, Height = SquareHeight };
    private readonly Ellipse _spot = new() { Width = 12, Height = 12, Stroke = Brushes.White, StrokeThickness = 2 };
    private readonly Rectangle _mark = new() { Width = StripWidth, Height = 3, Fill = Brushes.White };
    private double _hue, _strength, _value;

    public event Action<uint>? Picked;

    public ColorPicker()
    {
        Orientation = Orientation.Horizontal;
        _square.Children.Add(_hueFill);
        _square.Children.Add(Layer(new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0)));
        _square.Children.Add(Layer(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90)));
        _square.Children.Add(_spot);
        var rainbow = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(0, 1) };
        for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(FromHsv(i * 60 % 360, 1, 1), i / 6.0));
        _strip.Children.Add(new Rectangle { Width = StripWidth, Height = SquareHeight, Fill = rainbow });
        _strip.Children.Add(_mark);
        Children.Add(_square);
        Children.Add(_strip);
        Follow(_square, p =>
        {
            _strength = Math.Clamp(p.X / SquareWidth, 0, 1);
            _value = 1 - Math.Clamp(p.Y / SquareHeight, 0, 1);
        });
        Follow(_strip, p => _hue = Math.Clamp(p.Y / SquareHeight, 0, 0.9999) * 360);
        Draw();

        static Rectangle Layer(Brush fill) => new() { Width = SquareWidth, Height = SquareHeight, Fill = fill };
    }

    /// <summary>Shows a color without reporting it as picked.</summary>
    public void Show(uint rgb)
    {
        if (Current == rgb) return; // keeps the hue while the user passes through gray
        Color c = Theme.Color(rgb);
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), span = max - Math.Min(r, Math.Min(g, b));
        _value = max;
        _strength = max == 0 ? 0 : span / max;
        if (span > 0) _hue = 60 * (max == r ? ((g - b) / span + 6) % 6 : max == g ? (b - r) / span + 2 : (r - g) / span + 4);
        Draw();
    }

    private uint Current => Theme.Rgb(FromHsv(_hue, _strength, _value));

    private void Follow(Canvas area, Action<Point> move)
    {
        area.Background = Brushes.Transparent;
        area.MouseLeftButtonDown += (_, e) => { area.CaptureMouse(); Take(e); };
        area.MouseMove += (_, e) => { if (area.IsMouseCaptured) Take(e); };
        area.MouseLeftButtonUp += (_, _) => area.ReleaseMouseCapture();

        void Take(MouseEventArgs e)
        {
            move(e.GetPosition(area));
            Draw();
            Picked?.Invoke(Current);
            e.Handled = true;
        }
    }

    private void Draw()
    {
        _hueFill.Fill = new SolidColorBrush(FromHsv(_hue, 1, 1));
        Canvas.SetLeft(_spot, _strength * SquareWidth - 6);
        Canvas.SetTop(_spot, (1 - _value) * SquareHeight - 6);
        Canvas.SetTop(_mark, _hue / 360 * SquareHeight - 1.5);
    }

    private static Color FromHsv(double hue, double strength, double value)
    {
        double Part(double n)
        {
            double k = (n + hue / 60) % 6;
            return value - value * strength * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1));
        }
        return Color.FromRgb((byte)Math.Round(Part(5) * 255), (byte)Math.Round(Part(3) * 255), (byte)Math.Round(Part(1) * 255));
    }
}
