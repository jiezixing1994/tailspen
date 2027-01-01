using System.Text.Json.Serialization;

namespace Tailspen.Core;

/// <summary>
/// The camera a zone was drawn under: where the picture is on the screen and how steeply the camera looks down.
/// It turns screen positions into positions on a flat ground and back.
/// </summary>
/// <remarks>
/// The ground lies one unit below the camera, so lengths on it are only relative. League zooms by moving the camera
/// away, which scales the whole picture, so a zone's shape is right at any zoom. Why these numbers: docs/design.md.
/// </remarks>
/// <param name="X">Middle of the picture, in screen pixels.</param>
/// <param name="Focal">Distance from the eye to the picture, in pixels.</param>
/// <param name="Tilt">Degrees the camera looks down. 90 is straight down, where a zone is an ordinary circle.</param>
public readonly record struct GroundView(double X, double Y, double Focal, double Tilt)
{
    public const double LeagueTilt = 56;
    private const double LeagueViewAngle = 40; // from the top of the picture to its bottom

    /// <summary>Keeps points near or past the horizon, or behind the camera, finite. They are far off the screen.</summary>
    private const double Nearest = 0.05;

    /// <summary>For surfaces without a ground, such as a whiteboard.</summary>
    public static readonly GroundView Flat = new(0, 0, 1000, 90);

    /// <param name="picture">Where the game or video is on the screen.</param>
    public static GroundView League(Area picture) => new(picture.X + picture.Width / 2, picture.Y + picture.Height / 2,
        picture.Height / 2 / Math.Tan(LeagueViewAngle / 2 * Math.PI / 180), LeagueTilt);

    private double Sin => Math.Sin(Tilt * Math.PI / 180);
    private double Cos => Math.Cos(Tilt * Math.PI / 180);

    /// <summary>A length on the ground that is this many pixels wide in the middle of the picture.</summary>
    public double Length(double pixels) => pixels / (Focal * Sin);

    /// <returns>X to the right, Y away from the camera.</returns>
    public InkPoint ToGround(InkPoint screen)
    {
        double right = (screen.X - X) / Focal, down = (screen.Y - Y) / Focal;
        double t = 1 / Math.Max(Sin + down * Cos, Nearest);
        return new(right * t, (Cos - down * Sin) * t);
    }

    public InkPoint ToScreen(InkPoint ground)
    {
        double away = Math.Max(ground.Y * Cos + Sin, Nearest);
        return new(X + Focal * ground.X / away, Y + Focal * (Cos - ground.Y * Sin) / away);
    }

    public bool IsNear(GroundView other) =>
        Math.Abs(X - other.X) < 0.11 && Math.Abs(Y - other.Y) < 0.11 && Math.Abs(Focal - other.Focal) < 0.11 && Math.Abs(Tilt - other.Tilt) < 0.11;

    /// <summary>False for numbers that only a damaged file can hold.</summary>
    [JsonIgnore]
    public bool IsGood => Math.Abs(X) < 1e6 && Math.Abs(Y) < 1e6 && Focal is > 1 and < 1e6 && Tilt is >= 30 and <= 90;
}

/// <summary>Circles and paths that look like they lie on the ground of the map.</summary>
public static class GroundZone
{
    /// <summary>Less than this is a click, because a hand never holds the mouse quite still.</summary>
    public const double ClickReach = 6;

    private const int Sides = 96;

    /// <summary>
    /// The edge on the screen, without repeating the first point. Drawing and the eraser both use it. The edge of a
    /// circle passes through <paramref name="to"/>; a click makes one as wide as <paramref name="size"/>. A path is
    /// a strip of that width with round ends.
    /// </summary>
    /// <param name="size">Width in pixels, as seen in the middle of the picture. The same size covers the same ground everywhere.</param>
    /// <param name="rim">True for the inner side of the rim. It is narrower far away, like something painted on the ground.</param>
    public static InkPoint[] Outline(GroundView view, Tool tool, InkPoint from, InkPoint to, double size, bool rim = false)
    {
        bool click = from.DistanceTo(to) < ClickReach;
        InkPoint a = view.ToGround(from), b = click ? a : view.ToGround(to);
        double radius = view.Length(size / 2);
        if (tool == Tool.GroundCircle)
        {
            if (!click) radius = a.DistanceTo(b);
            b = a;
        }
        if (rim) radius -= Math.Min(radius * 0.25, Math.Clamp(radius * 0.04, view.Length(3), view.Length(8)));

        // Half a circle around the end, then half a circle around the start. Without a length that is a whole circle.
        double along = Math.Atan2(b.Y - a.Y, b.X - a.X);
        return [.. Half(b, along - Math.PI / 2), .. Half(a, along + Math.PI / 2)];

        // Both ends of each half are included, so a path's long sides are straight.
        IEnumerable<InkPoint> Half(InkPoint center, double start) => Enumerable.Range(0, Sides / 2 + 1).Select(i =>
        {
            double angle = start + Math.PI * i / (Sides / 2);
            return view.ToScreen(new(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle)));
        });
    }
}
