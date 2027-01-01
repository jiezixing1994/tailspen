namespace Tailspen.Core;

/// <summary>One mark. While the mouse button is down it grows; afterwards only its fade clock changes.</summary>
public sealed class Stroke
{
    /// <summary>The visible fade takes this long and is part of the fade time, not added to it.</summary>
    public static readonly TimeSpan FadeDuration = TimeSpan.FromSeconds(0.5);

    private readonly OneEuroFilter? _filter;
    private readonly List<InkPoint> _points = [];

    internal Stroke(long id, InkStyle style, InkPoint start, TimeSpan now)
    {
        Id = id;
        Style = style;
        Tip = start;
        if (style.Tool.IsFreehand()) _filter = new OneEuroFilter();
        _points.Add(_filter?.Next(start, now) ?? start);
    }

    /// <summary>A finished mark as it was saved. Its points are final and must not be smoothed again.</summary>
    internal Stroke(long id, InkStyle style, IEnumerable<InkPoint> points, InkPoint tip, TimeSpan from, TimeSpan? until)
    {
        Id = id;
        Style = style;
        _points.AddRange(points);
        Tip = tip;
        From = from;
        Until = until;
        IsFinished = true;
    }

    /// <summary>Increases with every mark, so sorting by it gives drawing order. Negative for marks loaded from a file.</summary>
    public long Id { get; }
    public InkStyle Style { get; }

    /// <summary>The path for freehand marks. For the others only the start; the end is <see cref="Tip"/>.</summary>
    public IReadOnlyList<InkPoint> Points => _points;

    /// <summary>The real mouse position. Ink is drawn up to here so it stays attached to the cursor.</summary>
    public InkPoint Tip { get; private set; }

    /// <summary>For text marks: what was typed. <see cref="Points"/>[0] is its top left, <see cref="Tip"/> its bottom right.</summary>
    public string? Text { get; internal init; }

    /// <summary>For numbered steps.</summary>
    public int Number { get; internal init; }

    /// <summary>For zones on the ground: the camera they were drawn under. Null for all other marks.</summary>
    public GroundView? Ground { get; internal init; }

    public bool IsFinished { get; private set; }

    /// <summary>When the fade clock started, or null while drawing or on a surface that keeps ink.</summary>
    public TimeSpan? ClockStart { get; private set; }

    /// <summary>On a replay: the replay time the mark belongs to. It shows from here.</summary>
    public TimeSpan From { get; internal set; }

    /// <summary>On a replay: the replay time at which it is gone, or null if it stays.</summary>
    public TimeSpan? Until { get; internal set; }

    /// <summary>A seek can land slightly before the time asked for. The mark should show there too.</summary>
    public static readonly TimeSpan EarlyShow = TimeSpan.FromSeconds(0.25);

    /// <summary>True if the mark shows at this replay time.</summary>
    public bool IsAt(TimeSpan time) => time >= From - EarlyShow && (Until is not { } until || time < until);

    /// <summary>The same mark, read from another file. Files keep a tenth of a pixel.</summary>
    public bool IsCopyOf(Stroke other)
    {
        return (From - other.From).Duration() < TimeSpan.FromMilliseconds(1) && Style == other.Style && Text == other.Text && Number == other.Number &&
            Points.Count == other.Points.Count && Points.Zip(other.Points).All(p => Near(p.First, p.Second)) && Near(Tip, other.Tip) &&
            (Ground is { } ground ? other.Ground is { } theirs && ground.IsNear(theirs) : other.Ground is null);

        static bool Near(InkPoint a, InkPoint b) => Math.Abs(a.X - b.X) < 0.11 && Math.Abs(a.Y - b.Y) < 0.11;
    }

    /// <summary>Like <see cref="Fade"/>, on the replay clock.</summary>
    public double FadeAt(TimeSpan time) => Until is { } until ? Math.Clamp((until - time) / FadeDuration, 0, 1) : 1;

    /// <param name="straight">Shift is down: snap lines to 45 degrees, boxes to squares and ellipses to circles.</param>
    internal void Extend(InkPoint raw, TimeSpan now, bool straight = false)
    {
        if (_filter is not null)
        {
            Tip = raw;
            _points.Add(_filter.Next(raw, now));
        }
        else if (Style.Tool is not (Tool.Step or Tool.Text))
        {
            // Zones are picked with Shift, which may still be down when the drag begins.
            Tip = straight && !Style.Tool.IsOnGround() ? Straighten(raw) : raw;
        }
    }

    internal void Finish(InkPoint? end = null)
    {
        if (end is { } e) Tip = e;
        if (_filter is not null && _points[^1] != Tip) _points.Add(Tip);
        IsFinished = true;
    }

    internal void StartClock(TimeSpan now) => ClockStart = now;
    internal void StopClock() => ClockStart = null;

    public bool IsGone(TimeSpan now) => Fade(now) <= 0;

    /// <summary>1 while fully visible, falling to 0 over the last <see cref="FadeDuration"/>.</summary>
    public double Fade(TimeSpan now)
    {
        if (ClockStart is not { } start || Style.FadeAfter is not { } after) return 1;
        return Math.Clamp((start + after - now) / FadeDuration, 0, 1);
    }

    /// <summary>True if any part of this mark may lie in the given area.</summary>
    public bool Overlaps(double x, double y, double width, double height)
    {
        bool zone = Style.Tool.IsOnGround(); // its size is already in its outline
        double reach = zone ? 0 : Style.Size / 2;
        IEnumerable<InkPoint> all = Style.Tool == Tool.Text ? [_points[0], Tip] : zone ? Outline() : Outline().Append(Tip);
        double left = all.Min(p => p.X) - reach, right = all.Max(p => p.X) + reach, top = all.Min(p => p.Y) - reach, bottom = all.Max(p => p.Y) + reach;
        return left < x + width && right > x && top < y + height && bottom > y;
    }

    /// <summary>True if a round eraser of the given width touches this mark.</summary>
    public bool Touches(InkPoint p, double eraserSize)
    {
        double reach = eraserSize / 2;
        InkPoint a = _points[0], b = Tip;
        switch (Style.Tool)
        {
            case Tool.Text:
                double dx = Math.Max(Math.Max(a.X - p.X, 0), p.X - b.X), dy = Math.Max(Math.Max(a.Y - p.Y, 0), p.Y - b.Y);
                return dx * dx + dy * dy <= reach * reach;
            case Tool.Step:
                return a.DistanceTo(p) <= reach + Style.Size / 2;
        }

        if (!Style.Tool.IsOnGround()) reach += Style.Size / 2;
        IReadOnlyList<InkPoint> path = Outline();
        if (path.Count == 1) return path[0].DistanceTo(p) <= reach;
        for (int i = 1; i < path.Count; i++)
            if (DistanceToSegment(p, path[i - 1], path[i]) <= reach) return true;
        return false;
    }

    /// <summary>For zones on the ground: the outer or inner side of the rim.</summary>
    public InkPoint[] ZoneEdge(bool inner) => GroundZone.Outline(Ground ?? GroundView.Flat, Style.Tool, _points[0], Tip, Style.Size, inner);

    private IReadOnlyList<InkPoint> Outline()
    {
        InkPoint a = _points[0], b = Tip;
        switch (Style.Tool)
        {
            case Tool.Box:
                return [a, new(b.X, a.Y), b, new(a.X, b.Y), a];
            case Tool.Ellipse:
                const int sides = 48;
                double cx = (a.X + b.X) / 2, cy = (a.Y + b.Y) / 2, rx = (b.X - a.X) / 2, ry = (b.Y - a.Y) / 2;
                return [.. Enumerable.Range(0, sides + 1).Select(i =>
                    new InkPoint(cx + rx * Math.Cos(2 * Math.PI * i / sides), cy + ry * Math.Sin(2 * Math.PI * i / sides)))];
            case Tool.GroundCircle or Tool.GroundPath:
                InkPoint[] edge = ZoneEdge(inner: false);
                return [.. edge, edge[0]];
            case Tool.Arrow or Tool.Line:
                return [a, b];
            default:
                return _points;
        }
    }

    private InkPoint Straighten(InkPoint raw)
    {
        InkPoint a = _points[0];
        double dx = raw.X - a.X, dy = raw.Y - a.Y;
        if (Style.Tool is Tool.Box or Tool.Ellipse)
        {
            double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
            return new(a.X + (dx < 0 ? -side : side), a.Y + (dy < 0 ? -side : side));
        }
        double angle = Math.Round(Math.Atan2(dy, dx) / (Math.PI / 4)) * (Math.PI / 4);
        double length = dx * Math.Cos(angle) + dy * Math.Sin(angle);
        return new(a.X + length * Math.Cos(angle), a.Y + length * Math.Sin(angle));
    }

    private static double DistanceToSegment(InkPoint p, InkPoint a, InkPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, squared = dx * dx + dy * dy;
        double t = squared == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / squared, 0, 1);
        return p.DistanceTo(new(a.X + t * dx, a.Y + t * dy));
    }
}
