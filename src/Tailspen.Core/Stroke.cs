namespace Tailspen.Core;

/// <summary>A position in physical screen pixels, measured across all monitors.</summary>
public readonly record struct InkPoint(double X, double Y);

/// <summary>Everything that decides how a mark looks and how long it lasts.</summary>
/// <param name="ColorRgb">0xRRGGBB.</param>
/// <param name="Size">Line width in physical pixels.</param>
/// <param name="FadeAfter">Time from finishing the mark until it is gone, or null to keep it.</param>
public sealed record InkStyle(uint ColorRgb, double Size, TimeSpan? FadeAfter);

/// <summary>One mark. While the mouse button is down it grows; afterwards only its fade clock changes.</summary>
public sealed class Stroke
{
    /// <summary>The visible fade takes this long and is part of the fade time, not added to it.</summary>
    public static readonly TimeSpan FadeDuration = TimeSpan.FromSeconds(0.5);

    private readonly OneEuroFilter _filter = new();
    private readonly List<InkPoint> _points = [];

    internal Stroke(long id, InkStyle style, InkPoint start, TimeSpan now)
    {
        Id = id;
        Style = style;
        Tip = start;
        _points.Add(_filter.Next(start, now));
    }

    /// <summary>Increases with every mark, so sorting by it gives drawing order.</summary>
    public long Id { get; }
    public InkStyle Style { get; }
    public IReadOnlyList<InkPoint> Points => _points;

    /// <summary>The real mouse position. Ink is drawn up to here so it stays attached to the cursor.</summary>
    public InkPoint Tip { get; private set; }

    public bool IsFinished { get; private set; }

    /// <summary>When the fade clock started, or null while drawing or on a surface that keeps ink.</summary>
    public TimeSpan? ClockStart { get; private set; }

    internal void Extend(InkPoint raw, TimeSpan now)
    {
        Tip = raw;
        _points.Add(_filter.Next(raw, now));
    }

    internal void Finish()
    {
        if (_points[^1] != Tip) _points.Add(Tip);
        IsFinished = true;
    }

    internal void StartClock(TimeSpan now) => ClockStart = now;
    internal void StopClock() => ClockStart = null;

    public bool IsGone(TimeSpan now) => Opacity(now) <= 0;

    /// <summary>1 while fully visible, falling to 0 over the last <see cref="FadeDuration"/>.</summary>
    public double Opacity(TimeSpan now)
    {
        if (ClockStart is not { } start || Style.FadeAfter is not { } after) return 1;
        return Math.Clamp((start + after - now) / FadeDuration, 0, 1);
    }
}
