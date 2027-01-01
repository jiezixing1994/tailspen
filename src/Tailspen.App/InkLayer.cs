using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>Draws marks for one monitor. Works in physical screen pixels, so ink lands where the mouse is.</summary>
internal sealed class InkLayer : FrameworkElement
{
    /// <summary>
    /// Windows sends the mouse straight through fully transparent pixels, so the live screen has the least
    /// visible fill that still catches it. It is always there: painting it only when drawing starts would
    /// let a quick first click slip through. Whether clicks go through is decided by the window style.
    /// </summary>
    public static readonly Brush MouseCatcher = Theme.Frozen(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));

    private static readonly Typeface TextFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Brush EdgeBrush = Theme.Frozen(new SolidColorBrush(Color.FromRgb(20, 21, 30)));

    /// <summary>A thin dark edge keeps bright lines readable on a bright map.</summary>
    private const double EdgeWidth = 1;

    private readonly ContainerVisual _root = new();
    private readonly ContainerVisual _marks = new();
    private readonly DrawingVisual _overlay = new(); // eraser ring or screenshot selection
    private readonly Dictionary<Stroke, StrokeVisual> _visuals = [];
    private readonly Int32Rect _monitor;
    private readonly Brush _fill;
    private readonly BitmapSource? _picture;
    private double _scale = 1;

    public InkLayer(Int32Rect monitor, Brush fill, BitmapSource? picture)
    {
        _monitor = monitor;
        _fill = fill;
        _picture = picture;
        _root.Children.Add(_marks);
        _root.Children.Add(_overlay);
        AddVisualChild(_root);
        SetScale(1);
    }

    /// <summary>Every monitor's layer holds every mark, because marks can cross. This asks if any shows on this one.</summary>
    public bool HasMarks => _visuals.Keys.Any(s => s.Overlaps(_monitor.X, _monitor.Y, _monitor.Width, _monitor.Height));

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _root;

    /// <param name="scale">Physical pixels per WPF unit on this monitor, such as 1.5 at 150%.</param>
    public void SetScale(double scale)
    {
        _scale = scale;
        _root.Transform = new MatrixTransform(1 / scale, 0, 0, 1 / scale, -_monitor.X / scale, -_monitor.Y / scale);
        InvalidateVisual();
    }

    public InkPoint ToScreen(Point p) => new(_monitor.X + p.X * _scale, _monitor.Y + p.Y * _scale);

    protected override void OnRender(DrawingContext dc)
    {
        var area = new Rect(0, 0, _monitor.Width / _scale, _monitor.Height / _scale);
        if (_picture is not null) dc.DrawImage(_picture, area);
        else dc.DrawRectangle(_fill, null, area);
    }

    /// <summary>The picture with its marks, at full resolution.</summary>
    public BitmapSource ToImage()
    {
        _overlay.RenderOpen().Close();
        var image = new RenderTargetBitmap(_monitor.Width, _monitor.Height, 96 * _scale, 96 * _scale, PixelFormats.Pbgra32);
        image.Render(this);
        image.Freeze();
        return image;
    }

    /// <summary>Makes the picture match the given marks. Only what changed is redrawn.</summary>
    public void Sync(IReadOnlyList<Stroke> strokes, Stroke? active)
    {
        var wanted = new HashSet<Stroke>(strokes);
        if (active is not null) wanted.Add(active);
        foreach (Stroke gone in _visuals.Keys.Where(s => !wanted.Contains(s)).ToArray())
        {
            _marks.Children.Remove(_visuals[gone]);
            _visuals.Remove(gone);
        }
        foreach (Stroke s in wanted.OrderBy(s => s.Id))
        {
            if (_visuals.TryGetValue(s, out StrokeVisual? visual))
            {
                visual.Update();
                continue;
            }
            visual = new StrokeVisual(s);
            visual.Update();
            int index = _visuals.Keys.Count(k => k.Id < s.Id);
            _visuals.Add(s, visual);
            _marks.Children.Insert(index, visual);
        }
    }

    public void UpdateStroke(Stroke stroke)
    {
        if (_visuals.TryGetValue(stroke, out StrokeVisual? visual)) visual.Update();
    }

    public void UpdateFading(InkDocument ink, TimeSpan now)
    {
        foreach ((Stroke stroke, StrokeVisual visual) in _visuals)
        {
            double opacity = ink.Fade(stroke, now) * stroke.Style.Opacity;
            if (visual.Opacity != opacity) visual.Opacity = opacity;
        }
    }

    /// <summary>Shows how wide the eraser or brush is. Null hides it.</summary>
    public void ShowRing(InkPoint? at, double size)
    {
        using DrawingContext dc = _overlay.RenderOpen();
        if (at is not { } p) return;
        dc.DrawEllipse(null, new Pen(EdgeBrush, 3), new(p.X, p.Y), size / 2, size / 2);
        dc.DrawEllipse(null, new Pen(Brushes.White, 1.2), new(p.X, p.Y), size / 2, size / 2);
    }

    /// <summary>Shows the zone a click would place, lying on the ground.</summary>
    public void ShowZone(IReadOnlyList<InkPoint> edge)
    {
        using DrawingContext dc = _overlay.RenderOpen();
        Geometry shape = Theme.Frozen<Geometry>(new PathGeometry([Closed(edge)]));
        dc.DrawGeometry(null, new Pen(EdgeBrush, 3), shape);
        dc.DrawGeometry(null, new Pen(Brushes.White, 1.2), shape);
    }

    private static PathFigure Closed(IReadOnlyList<InkPoint> edge) =>
        new(new(edge[0].X, edge[0].Y), [new PolyLineSegment(edge.Skip(1).Select(p => new Point(p.X, p.Y)), true)], closed: true);

    /// <summary>Screenshot: dims everything outside the chosen area.</summary>
    public void ShowSelection(Rect? area)
    {
        using DrawingContext dc = _overlay.RenderOpen();
        var all = new RectangleGeometry(new Rect(_monitor.X, _monitor.Y, _monitor.Width, _monitor.Height));
        var dim = new SolidColorBrush(Color.FromArgb(120, 6, 7, 8));
        if (area is not { } r)
        {
            dc.DrawGeometry(dim, null, all);
            return;
        }
        dc.DrawGeometry(dim, null, new CombinedGeometry(GeometryCombineMode.Exclude, all, new RectangleGeometry(r)));
        dc.DrawRectangle(null, new Pen(Brushes.White, 1.5), r);
    }

    public static FormattedText Layout(string text, double size, Brush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, TextFace, size, brush, 1);

    /// <summary>
    /// One mark. A growing freehand mark is split into finished pieces that are never redrawn and a short
    /// tail that is, so a long mark costs no more per mouse movement than a short one.
    /// </summary>
    private sealed class StrokeVisual : ContainerVisual
    {
        private const int PiecePoints = 32;

        /// <summary>A zone's inside, so the fight in it stays readable. Its rim is almost solid.</summary>
        private const double ZoneFill = 0.22, ZoneRim = 0.9;

        private readonly Stroke _stroke;
        private readonly InkStyle _style;
        private readonly Brush _brush;
        private readonly Pen _pen;
        private readonly Pen? _edge;
        private readonly ContainerVisual _edges = new(), _inks = new(); // all edges lie below all ink
        private readonly DrawingVisual _edgeTail = new(), _inkTail = new();
        private int _next = 1; // first point that is not part of a finished piece
        private bool _done;

        public StrokeVisual(Stroke stroke)
        {
            _stroke = stroke;
            _style = stroke.Style;
            _brush = Theme.Ink(_style.ColorRgb);
            _pen = MakePen(_brush, _style.Size);
            if (_style.Opacity == 1) _edge = MakePen(EdgeBrush, _style.Size + 2 * EdgeWidth);
            Opacity = _style.Opacity;
            _edges.Children.Add(_edgeTail);
            _inks.Children.Add(_inkTail);
            Children.Add(_edges);
            Children.Add(_inks);
        }

        private Pen MakePen(Brush brush, double width) => Theme.Frozen(new Pen(brush, width)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round, DashCap = PenLineCap.Round,
            // Dash lengths are multiples of the pen's width, so the edge's wider pen needs smaller ones to line up.
            DashStyle = _style.Dashed ? new DashStyle([1.6 * _style.Size / width, 2.4 * _style.Size / width], 0) : DashStyles.Solid,
        });

        public void Update()
        {
            if (_done) return;
            if (_style.Tool == Tool.Text) DrawText();
            else if (_style.Tool == Tool.Step) DrawStep();
            else if (_style.Tool.IsOnGround()) DrawZone();
            else if (_style.Tool.IsFreehand()) DrawFreehand();
            else Paint(_edgeTail, _inkTail, Shape(), TipOf(At(_stroke.Points[0])));
            _done = _stroke.IsFinished;
        }

        private void DrawFreehand()
        {
            IReadOnlyList<InkPoint> p = _stroke.Points;
            // A click without movement has no length, and WPF draws nothing for it. Make it a dot.
            if (_stroke.Tip == p[0] && p.All(q => q == p[0]))
            {
                Dot(_edgeTail, _edge, At(p[0]));
                Dot(_inkTail, _pen, At(p[0]));
                return;
            }
            // Dashes would restart in every piece, so a dashed line is always drawn whole.
            while (!_style.Dashed && p.Count - 1 - _next >= PiecePoints)
            {
                DrawingVisual edge = new(), ink = new();
                Paint(edge, ink, Curve(p, _next, _next + PiecePoints, toEnd: false), null);
                _edges.Children.Insert(_edges.Children.Count - 1, edge);
                _inks.Children.Insert(_inks.Children.Count - 1, ink);
                _next += PiecePoints;
            }
            Paint(_edgeTail, _inkTail, Curve(p, _next, p.Count - 1, toEnd: true), _style.Tip == LineTip.None ? null : TipOf(Before(p)));
        }

        private void Paint(DrawingVisual edge, DrawingVisual ink, Geometry line, (Geometry Shape, bool Filled)? tip)
        {
            using (DrawingContext dc = edge.RenderOpen())
            {
                if (_edge is not null)
                {
                    dc.DrawGeometry(null, _edge, line);
                    if (tip is { } t) dc.DrawGeometry(t.Filled ? EdgeBrush : null, Solid(EdgeBrush, _style.Size + 2 * EdgeWidth), t.Shape);
                }
            }
            using (DrawingContext dc = ink.RenderOpen())
            {
                dc.DrawGeometry(null, _pen, line);
                if (tip is { } t) dc.DrawGeometry(t.Filled ? _brush : null, Solid(_brush, _style.Size), t.Shape);
            }
        }

        private static Pen Solid(Brush brush, double width) =>
            new(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

        private static void Dot(DrawingVisual target, Pen? pen, Point at)
        {
            using DrawingContext dc = target.RenderOpen();
            if (pen is not null) dc.DrawEllipse(pen.Brush, null, at, pen.Thickness / 2, pen.Thickness / 2);
        }

        /// <summary>Curves through points [from, to): each point bends the line between the midpoints beside it.</summary>
        private StreamGeometry Curve(IReadOnlyList<InkPoint> p, int from, int to, bool toEnd)
        {
            var shape = new StreamGeometry();
            using (StreamGeometryContext g = shape.Open())
            {
                g.BeginFigure(from == 1 ? At(p[0]) : Middle(p[from - 1], p[from]), isFilled: false, isClosed: false);
                if (from == 1 && p.Count > 1) g.LineTo(Middle(p[0], p[1]), true, true);
                for (int i = from; i < to; i++) g.QuadraticBezierTo(At(p[i]), Middle(p[i], p[i + 1]), true, true);
                if (toEnd)
                {
                    g.LineTo(At(p[^1]), true, true);
                    g.LineTo(At(_stroke.Tip), true, true);
                }
            }
            shape.Freeze();
            return shape;
        }

        private Geometry Shape()
        {
            Point a = At(_stroke.Points[0]), b = At(_stroke.Tip);
            return Theme.Frozen<Geometry>(_style.Tool switch
            {
                Tool.Box => new RectangleGeometry(new Rect(a, b)),
                Tool.Ellipse => new EllipseGeometry(new Rect(a, b)),
                _ => new LineGeometry(a, b),
            });
        }

        /// <summary>Where the line came from, far enough back that a wobble at the end does not twist the tip.</summary>
        private Point Before(IReadOnlyList<InkPoint> p)
        {
            double back = TipLength;
            for (int i = p.Count - 1; i >= 0; i--)
                if (p[i].DistanceTo(_stroke.Tip) >= back) return At(p[i]);
            return At(p[0]);
        }

        private double TipLength => 8 + _style.Size * 2.2;

        /// <param name="from">The tip points away from here.</param>
        private (Geometry, bool)? TipOf(Point from)
        {
            Point end = At(_stroke.Tip);
            Vector along = end - from;
            if (_style.Tip == LineTip.None || along.Length < 1) return null;
            along.Normalize();
            double length = TipLength;
            switch (_style.Tip)
            {
                case LineTip.Dot:
                    return (Theme.Frozen(new EllipseGeometry(end, length * 0.35, length * 0.35)), true);
                case LineTip.Bar:
                    Vector side = new Vector(-along.Y, along.X) * length * 0.6;
                    return (Theme.Frozen(new LineGeometry(end - side, end + side)), false);
                case LineTip.OpenArrow:
                    return (Head(end, along, length, closed: false), false);
                case LineTip.DoubleArrow:
                    var both = new GeometryGroup { FillRule = FillRule.Nonzero };
                    both.Children.Add(Head(end, along, length, closed: true));
                    both.Children.Add(Head(At(_stroke.Points[0]), StartDirection(), length, closed: true));
                    return (Theme.Frozen(both), true);
                default:
                    return (Head(end, along, length, closed: true), true);
            }
        }

        private Vector StartDirection()
        {
            InkPoint start = _stroke.Points[0];
            InkPoint next = _stroke.Points.FirstOrDefault(q => q.DistanceTo(start) >= TipLength, _stroke.Tip);
            Vector v = At(start) - At(next);
            if (v.Length > 0) v.Normalize();
            return v;
        }

        private static StreamGeometry Head(Point end, Vector along, double length, bool closed)
        {
            var across = new Vector(-along.Y, along.X);
            var shape = new StreamGeometry();
            using (StreamGeometryContext g = shape.Open())
            {
                g.BeginFigure(end - along * length + across * length * 0.55, closed, closed);
                g.LineTo(end, true, true);
                g.LineTo(end - along * length - across * length * 0.55, true, true);
            }
            shape.Freeze();
            return shape;
        }

        private void DrawText()
        {
            FormattedText text = Layout(_stroke.Text!, _style.Size, _brush);
            Geometry outline = text.BuildGeometry(At(_stroke.Points[0]));
            using (DrawingContext dc = _edgeTail.RenderOpen()) dc.DrawGeometry(null, Solid(EdgeBrush, 3), outline);
            using (DrawingContext dc = _inkTail.RenderOpen()) dc.DrawGeometry(_brush, null, outline);
        }

        private void DrawZone()
        {
            PathFigure outer = Closed(_stroke.ZoneEdge(inner: false)), inner = Closed(_stroke.ZoneEdge(inner: true));
            using (DrawingContext dc = _edgeTail.RenderOpen())
            {
                dc.PushOpacity(0.5);
                dc.DrawGeometry(null, Solid(EdgeBrush, 2 * EdgeWidth), Theme.Frozen(new PathGeometry([outer, inner])));
            }
            using (DrawingContext dc = _inkTail.RenderOpen())
            {
                dc.PushOpacity(ZoneFill);
                dc.DrawGeometry(_brush, null, Theme.Frozen(new PathGeometry([inner])));
                dc.Pop();
                dc.PushOpacity(ZoneRim);
                dc.DrawGeometry(_brush, null, Theme.Frozen(new PathGeometry([outer, inner], FillRule.EvenOdd, null)));
            }
        }

        private void DrawStep()
        {
            Point center = At(_stroke.Points[0]);
            double r = _style.Size / 2;
            Color c = ((SolidColorBrush)_brush).Color;
            bool light = c.R * 0.299 + c.G * 0.587 + c.B * 0.114 > 150;
            using DrawingContext dc = _inkTail.RenderOpen();
            dc.DrawEllipse(_brush, new Pen(EdgeBrush, 2), center, r, r);
            FormattedText number = Layout(_stroke.Number.ToString(CultureInfo.InvariantCulture), r * 1.15, light ? EdgeBrush : Brushes.White);
            dc.DrawText(number, new Point(center.X - number.Width / 2, center.Y - number.Height / 2));
        }

        private static Point At(InkPoint p) => new(p.X, p.Y);
        private static Point Middle(InkPoint a, InkPoint b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
    }
}
