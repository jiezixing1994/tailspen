using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Tailspen.App;

/// <summary>Reads the colors and control styles in Theme.xaml, and builds the few text styles we use.</summary>
internal static class Theme
{
    public static readonly FontFamily Font = new("Segoe UI");

    public static void Load(Application app) =>
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/tailspen;component/Theme.xaml") });

    public static Brush Brush(string name) => (Brush)Application.Current.FindResource(name);
    public static Style Style(string name) => (Style)Application.Current.FindResource(name);

    public static TextBlock Text(string text, double size = 13, string color = "Text", bool strong = false) => new()
    {
        Text = text, FontSize = size, Foreground = Brush(color), TextWrapping = TextWrapping.Wrap,
        FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
    };

    public static Color Color(uint rgb) => System.Windows.Media.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    public static uint Rgb(Color c) => (uint)(c.R << 16 | c.G << 8 | c.B);

    public static SolidColorBrush Ink(uint rgb) => Frozen(new SolidColorBrush(Color(rgb)));

    public static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
