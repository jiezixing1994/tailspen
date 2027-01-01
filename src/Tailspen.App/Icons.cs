using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Tailspen.App;

/// <summary>
/// The icons, on a 24 by 24 grid: filled shapes with rounded corners and details cut out of them.
/// Cursor, pen, arrow, shapes, text, eraser, timer, undo and redo are WinTool's own drawings. The clear and
/// settings icons are from Lucide (see THIRD-PARTY.md). The others were drawn for tailspen to match.
/// </summary>
internal static class Icons
{
    /// <param name="Width">Outline width. It rounds the corners of a filled part and thickens a line.</param>
    private readonly record struct Part(string Path, double Width = 0, bool Filled = true, bool Flat = false);

    private static string Circle(double x, double y, double r) => FormattableString.Invariant($"M{x - r} {y}a{r} {r} 0 1 0 {2 * r} 0a{r} {r} 0 1 0 {-2 * r} 0z");

    public static readonly Geometry Cursor = Build([new("M4.6 3.9 19.8 10a.4.4 0 0 1 0 .75l-5.9 1.7a2 2 0 0 0-1.4 1.4l-1.75 5.9a.4.4 0 0 1-.75 0L3.9 4.6a.55.55 0 0 1 .7-.7z", 1.8)]);
    public static readonly Geometry Pen = Build(
        [new("M20.6 7.1a2.65 2.65 0 0 0-3.75-3.75L4.2 16.1a1.6 1.6 0 0 0-.4.67l-1.2 3.95a.5.5 0 0 0 .63.62l3.95-1.2c.25-.08.48-.22.67-.4z", 1.6)],
        [new("M13.6 5.4l5 5", 1.9, false, true)]);
    public static readonly Geometry Highlighter = Build(
        [new("M14.2 3.6 20.4 9.8 12.4 15.4 8.6 11.6z", 2), new("M6.9 12.6 11.4 17.1 9.6 18.2H4.6z", 1.4), new("M3.6 21.6H20.4", 2.4, false)],
        [new("M7.2 10.9 13.1 16.8", 1.7, false, true)]);
    public static readonly Geometry Area = Build(
        [new("M4 14.5C3.2 9 7.5 4 13 4.2c5 .2 8.2 4 7.6 8.6-.6 4.7-4.3 7.6-9 7.4C7.6 20 4.5 18 4 14.5z", 1.6)],
        [new(Circle(12.4, 12.2, 4.6)), ],
        [new(Circle(12.4, 12.2, 2.5))]);
    public static readonly Geometry Arrow = Build([new("M5 19 14 10", 3.6, false), new("M10 4.6h9.4V14z", 1.8)]);
    public static readonly Geometry Shapes = Build([new("M12 3.2 16 9.4H8z", 1.8), new("M4.2 13h5a1.8 1.8 0 0 1 1.8 1.8v5a1.8 1.8 0 0 1-1.8 1.8h-5a1.8 1.8 0 0 1-1.8-1.8v-5A1.8 1.8 0 0 1 4.2 13z"), new(Circle(17.4, 17.3, 4.5))]);
    public static readonly Geometry Line = Build([new("M5 19 19 5", 3.4, false)]);
    public static readonly Geometry Box = Build([new("M4.5 5.5h15v13h-15z", 2.8, false)]);
    public static readonly Geometry Ellipse = Build([new(Circle(12, 12, 7.8), 2.8, false)]);
    public static readonly Geometry GroundCircle = Build([new("M7.4 13.2C4.6 13.9 2.8 15.2 2.8 16.7c0 2.5 4.1 4.4 9.2 4.4s9.2-1.9 9.2-4.4c0-1.5-1.8-2.8-4.6-3.5", 2.6, false), new("M12 16.6C9.3 12.9 7.9 10.5 7.9 8a4.1 4.1 0 0 1 8.2 0c0 2.5-1.4 4.9-4.1 8.6z", 1.4)], [new(Circle(12, 7.9, 1.8))]);
    public static readonly Geometry GroundPath = Build([new("M9.6 5h4.8L21 19H3z", 1.8)], [new("M12 7.4v2M12 12v3.2", 1.9, false)]);
    public static readonly Geometry Text = Build([new("M4.4 4h15.2v4.4h-2.2V6.9h-3.6v10.9h1.9V20H8.3v-2.2h1.9V6.9H6.6v1.5H4.4z", 1.2)]);
    public static readonly Geometry Step = Build([new(Circle(12, 12, 9.4))], [new("M9.6 9.2 12.6 7v10", 2.4, false)]);
    public static readonly Geometry Eraser = Build(
        [new("M7.4 20.4 3.1 16.1a1.7 1.7 0 0 1 0-2.4l9.6-9.6a1.7 1.7 0 0 1 2.4 0l5.4 5.4a1.7 1.7 0 0 1 0 2.4l-8.4 8.5z", 1.6), new("M11.5 20.4H21", 2, false)],
        [new("M6.4 9.9l8.5 8.5", 1.9, false, true)]);
    public static readonly Geometry Timer = Build([new(Circle(12, 14, 8.4)), new("M9.8 2.7h4.4", 2.6, false)], [new("M12 14.2 15 11", 2.3, false)]);
    public static readonly Geometry Undo = Build([new("M8 9h6.4a5.3 5.3 0 0 1 0 10.6H11", 3, false), new("M9 4.2v9.6L3.4 9z", 1.8)]);
    public static readonly Geometry Redo = Build([new("M16 9H9.6a5.3 5.3 0 0 0 0 10.6H13", 3, false), new("M15 4.2v9.6L20.6 9z", 1.8)]);
    public static readonly Geometry Freeze = Build(
        [new("M5 4h14a2.4 2.4 0 0 1 2.4 2.4v8.8A2.4 2.4 0 0 1 19 17.6H5a2.4 2.4 0 0 1-2.4-2.4V6.4A2.4 2.4 0 0 1 5 4z"), new("M8.5 21h7", 2.4, false)],
        [new("M9.8 8v5.6M14.2 8v5.6", 2.3, false)]);
    public static readonly Geometry Board = Build(
        [new("M4.2 3.6h15.6a1.6 1.6 0 0 1 1.6 1.6v9a1.6 1.6 0 0 1-1.6 1.6H4.2a1.6 1.6 0 0 1-1.6-1.6v-9a1.6 1.6 0 0 1 1.6-1.6z"), new("M9 17 7 21.4M15 17l2 4.4", 2.4, false)],
        [new("M6.8 11.6c1.8-4.4 3.4-3.8 4.2-1.6s2.6 2 5.6-1.8", 2, false)]);
    public static readonly Geometry Camera = Build(
        [new("M8.6 5 9.8 3.6h4.4L15.4 5h3.4a2.6 2.6 0 0 1 2.6 2.6v9.8a2.6 2.6 0 0 1-2.6 2.6H5.2a2.6 2.6 0 0 1-2.6-2.6V7.6A2.6 2.6 0 0 1 5.2 5z")],
        [new(Circle(12, 12.6, 4.1))], [new(Circle(12, 12.6, 1.9))]);
    public static readonly Geometry Record = Build(
        [new("M4.8 5h9.6a2.4 2.4 0 0 1 2.4 2.4v9.2a2.4 2.4 0 0 1-2.4 2.4H4.8a2.4 2.4 0 0 1-2.4-2.4V7.4A2.4 2.4 0 0 1 4.8 5z"), new("M18.6 10.4 21 8.6v6.8l-2.4-1.8z", 1.6)],
        [new(Circle(9.6, 12, 3.3))]);
    public static readonly Geometry Microphone = Build([new("M12 3.4a3.2 3.2 0 0 1 3.2 3.2v5a3.2 3.2 0 0 1-6.4 0v-5A3.2 3.2 0 0 1 12 3.4z", 1), new("M5.6 11.4a6.4 6.4 0 0 0 12.8 0M12 17.8v3.2M8.6 21h6.8", 2, false)]);
    public static readonly Geometry MicrophoneOff = Build(
        [new("M12 3.4a3.2 3.2 0 0 1 3.2 3.2v5a3.2 3.2 0 0 1-6.4 0v-5A3.2 3.2 0 0 1 12 3.4z", 1), new("M5.6 11.4a6.4 6.4 0 0 0 12.8 0M12 17.8v3.2M8.6 21h6.8", 2, false)],
        [new("M3.4 4.6 19.4 20.6", 3.6, false)], [new("M4.4 3.6 20.4 19.6", 2, false)]);
    public static readonly Geometry Pause = Build([new("M8 5.4v13.2M16 5.4v13.2", 4, false)]);
    public static readonly Geometry Play = Build([new("M7.6 5.4v13.2L18.6 12z", 2.4)]);
    public static readonly Geometry Stop = Build([new("M6.6 6.6h10.8v10.8H6.6z", 2.4)]);
    public static readonly Geometry Close = Build([new("M6.5 6.5 17.5 17.5M17.5 6.5 6.5 17.5", 2.6, false)]);
    public static readonly Geometry Replay = Build(
        [new("M5 3.6h14a2.4 2.4 0 0 1 2.4 2.4v7.6A2.4 2.4 0 0 1 19 16H5a2.4 2.4 0 0 1-2.4-2.4V6A2.4 2.4 0 0 1 5 3.6z"), new("M3.4 20.4H20.6", 1.8, false), new(Circle(9, 20.4, 2.3))],
        [new("M10.2 6.9 14.9 9.8 10.2 12.7z", 1.2)]);
    public static readonly Geometry Previous = Build([new("M17.4 5.6v12.8L8.6 12z", 2), new("M5.4 5.4v13.2", 2.8, false)]);
    public static readonly Geometry Next = Build([new("M6.6 5.6v12.8L15.4 12z", 2), new("M18.6 5.4v13.2", 2.8, false)]);
    public static readonly Geometry Clear = Build(
        [new("M16 22l-1-4M8 22l1-4M19 14a1 1 0 0 0 1-1v-1a2 2 0 0 0-2-2h-3a1 1 0 0 1-1-1V4a2 2 0 0 0-4 0v5a1 1 0 0 1-1 1H6a2 2 0 0 0-2 2v1a1 1 0 0 0 1 1M19 14H5l-1.973 6.767A1 1 0 0 0 4 22h16a1 1 0 0 0 .973-1.233z", 1.9, false)]);
    public static readonly Geometry Keys = Build(
        [new("M4.6 5.6h14.8A2.2 2.2 0 0 1 21.6 7.8v8.4a2.2 2.2 0 0 1-2.2 2.2H4.6a2.2 2.2 0 0 1-2.2-2.2V7.800A2.200 2.200 0 0 1 4.600 5.600z")],
        [new("M6.4 9.500h.01M10.100 9.500h.01M13.800 9.500h.01M17.500 9.500h.01", 2.200, false), new("M8 14.400h8", 2.200, false)]);
    public static readonly Geometry Settings = Build(
        [new("M9.671 4.136a2.34 2.34 0 0 1 4.659 0 2.34 2.34 0 0 0 3.319 1.915 2.34 2.34 0 0 1 2.33 4.033 2.34 2.34 0 0 0 0 3.831 2.34 2.34 0 0 1-2.33 4.033 2.34 2.34 0 0 0-3.319 1.915 2.34 2.34 0 0 1-4.659 0 2.34 2.34 0 0 0-3.32-1.915 2.34 2.34 0 0 1-2.33-4.033 2.34 2.34 0 0 0 0-3.831A2.34 2.34 0 0 1 6.35 6.051a2.34 2.34 0 0 0 3.319-1.915", 1.9, false), new(Circle(12, 12, 3), 1.9, false)]);

    /// <param name="cut">Taken out of the body.</param>
    /// <param name="island">Put back inside the cut.</param>
    private static Geometry Build(Part[] body, Part[]? cut = null, Part[]? island = null)
    {
        Geometry shape = Join(body);
        if (cut is not null) shape = Geometry.Combine(shape, Join(cut), GeometryCombineMode.Exclude, null, 0.02, ToleranceType.Absolute);
        if (island is not null) shape = Geometry.Combine(shape, Join(island), GeometryCombineMode.Union, null, 0.02, ToleranceType.Absolute);
        return Theme.Frozen(shape);
    }

    private static Geometry Join(Part[] parts)
    {
        Geometry all = Geometry.Empty;
        foreach (Part part in parts)
        {
            Geometry path = Geometry.Parse(part.Path);
            if (part.Filled) all = Geometry.Combine(all, path, GeometryCombineMode.Union, null, 0.02, ToleranceType.Absolute);
            if (part.Width == 0) continue;
            PenLineCap cap = part.Flat ? PenLineCap.Flat : PenLineCap.Round;
            var pen = new Pen(Brushes.Black, part.Width) { LineJoin = PenLineJoin.Round, StartLineCap = cap, EndLineCap = cap };
            all = Geometry.Combine(all, path.GetWidenedPathGeometry(pen, 0.02, ToleranceType.Absolute), GeometryCombineMode.Union, null, 0.02, ToleranceType.Absolute);
        }
        return all;
    }

    /// <summary>An icon as an element. The canvas keeps every icon on the same 24 by 24 grid.</summary>
    public static FrameworkElement Show(Geometry icon, double size = 20, Brush? fill = null)
    {
        var picture = new Path { Data = icon, Fill = fill ?? Theme.Brush("Quiet") };
        var grid = new System.Windows.Controls.Canvas { Width = 24, Height = 24 };
        grid.Children.Add(picture);
        return new System.Windows.Controls.Viewbox { Width = size, Height = size, Child = grid, IsHitTestVisible = false, Tag = picture };
    }

    public static void Tint(FrameworkElement icon, Brush fill) => ((Path)icon.Tag).Fill = fill;
}
