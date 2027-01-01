namespace Tailspen.Core;

public enum Tool { Pen, Highlighter, Area, Arrow, Line, Box, Ellipse, GroundCircle, GroundPath, Text, Step, Eraser }

/// <summary>What is drawn at the end of a pen line or arrow.</summary>
public enum LineTip { None, Arrow, OpenArrow, DoubleArrow, Dot, Bar }

/// <summary>A position in physical screen pixels, measured across all monitors.</summary>
public readonly record struct InkPoint(double X, double Y)
{
    public double DistanceTo(InkPoint other) => Math.Sqrt(Math.Pow(X - other.X, 2) + Math.Pow(Y - other.Y, 2));
}

/// <summary>Everything that decides how a mark looks and how long it lasts.</summary>
/// <param name="ColorRgb">0xRRGGBB.</param>
/// <param name="Size">Line width, text height or badge width, in physical pixels.</param>
/// <param name="FadeAfter">Time from finishing the mark until it is gone, or null to keep it.</param>
public sealed record InkStyle(Tool Tool, uint ColorRgb, double Size, TimeSpan? FadeAfter, bool Dashed = false, LineTip Tip = LineTip.None)
{
    /// <summary>Highlighter and area marks let the picture show through.</summary>
    public double Opacity => Tool switch { Tool.Highlighter => 0.4, Tool.Area => 0.3, _ => 1 };
}

public static class ToolFacts
{
    /// <summary>Follows the hand point by point, rather than being stretched between two points.</summary>
    public static bool IsFreehand(this Tool tool) => tool is Tool.Pen or Tool.Highlighter or Tool.Area;

    /// <summary>Lies on the ground of the map instead of flat on the screen.</summary>
    public static bool IsOnGround(this Tool tool) => tool is Tool.GroundCircle or Tool.GroundPath;

    public static bool CanDash(this Tool tool) => tool is Tool.Pen or Tool.Arrow or Tool.Line or Tool.Box or Tool.Ellipse;
    public static bool CanHaveTip(this Tool tool) => tool is Tool.Pen or Tool.Arrow;

    public static (double Min, double Max, double Default) Sizes(this Tool tool) => tool switch
    {
        Tool.Highlighter => (8, 80, 28),
        Tool.Area => (20, 300, 90),
        Tool.GroundCircle => (40, 1200, 260),
        Tool.GroundPath => (20, 400, 110),
        Tool.Text => (12, 160, 36),
        Tool.Step => (20, 140, 48),
        Tool.Eraser => (8, 160, 30),
        _ => (1, 40, 6),
    };

    public static string Name(this Tool tool) => tool switch
    {
        Tool.Area => "Area brush",
        Tool.GroundCircle => "Ground circle",
        Tool.GroundPath => "Ground path",
        Tool.Step => "Numbered steps",
        _ => tool.ToString(),
    };
}
