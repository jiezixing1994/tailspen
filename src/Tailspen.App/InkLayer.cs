using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>Draws marks for one monitor. Works in physical screen pixels, so ink lands where the mouse is.</summary>
internal sealed class InkLayer : FrameworkElement
{
    /// <summary>
    /// Windows sends the mouse straight through fully transparent pixels. This is the least visible
    /// fill that still catches it.
    /// </summary>
    private static readonly Brush MouseCatcher = Frozen(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));

    private readonly ContainerVisual _root = new();
    private readonly Dictionary<Stroke, StrokeVisual> _visuals = [];
    private readonly Int32Rect _monitor;
    private readonly BitmapSource? _picture;
    private double _scale = 1;
    private bool _catchMouse;

    /// <param name="picture">The still to draw on, or null for the live screen.</param>
    public InkLayer(Int32Rect monitor, BitmapSource? picture)
    {
        _monitor = monitor;
        _picture = picture;
        AddVisualChild(_root);
        SetScale(1);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _root;

    /// <param name="scale">Physical pixels per WPF unit on this monitor, such as 1.5 at 150%.</param>
    public void SetScale(double scale)
    {
        _scale = scale;
        _root.Transform = new MatrixTransform(1 / scale, 0, 0, 1 / scale, -_monitor.X / scale, -_monitor.Y / scale);
        InvalidateVisual();
    }

    public bool CatchMouse
    {
        set
        {
            if (_catchMouse == value) return;
            _catchMouse = value;
            InvalidateVisual();
        }
    }

    public InkPoint ToScreen(Point p) => new(_monitor.X + p.X * _scale, _monitor.Y + p.Y * _scale);

    protected override void OnRender(DrawingContext dc)
    {
        var area = new Rect(0, 0, _monitor.Width / _scale, _monitor.Height / _scale);
        if (_picture is not null) dc.DrawImage(_picture, area);
        else if (_catchMouse) dc.DrawRectangle(MouseCatcher, null, area);
    }

    /// <summary>Makes the picture match the given marks. Only what changed is redrawn.</summary>
    public void Sync(IReadOnlyList<Stroke> strokes, Stroke? active)
    {
        var wanted = new HashSet<Stroke>(strokes);
        if (active is not null) wanted.Add(active);
        foreach (Stroke gone in _visuals.Keys.Where(s => !wanted.Contains(s)).ToArray())
        {
            _root.Children.Remove(_visuals[gone]);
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
            _visuals.Add(s, visual);
            int index = _visuals.Keys.Count(k => k.Id < s.Id);
            _root.Children.Insert(index, visual);
        }
    }

    public void UpdateStroke(Stroke stroke)
    {
        if (_visuals.TryGetValue(stroke, out StrokeVisual? visual)) visual.Update();
    }

    public void UpdateFading(TimeSpan now)
    {
        foreach ((Stroke stroke, StrokeVisual visual) in _visuals)
        {
            double opacity = stroke.Opacity(now);
            if (visual.Opacity != opacity) visual.Opacity = opacity;
        }
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    /// <summary>
    /// One mark as a smooth curve. A growing mark is split into finished pieces that are never redrawn
    /// and a short tail that is, so a long mark costs no more per mouse movement than a short one.
    /// </summary>
    private sealed class StrokeVisual : ContainerVisual
    {
        private const int PiecePoints = 32;

        private readonly Stroke _stroke;
        private readonly Pen _pen;
        private readonly DrawingVisual _tail = new();
        private int _next = 1; // first point that is not part of a finished piece
        private bool _done;

        public StrokeVisual(Stroke stroke)
        {
            _stroke = stroke;
            uint c = stroke.Style.ColorRgb;
            var brush = Frozen(new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)));
            _pen = Frozen(new Pen(brush, stroke.Style.Size)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round,
            });
            Children.Add(_tail);
        }

        public void Update()
        {
            if (_done) return;
            IReadOnlyList<InkPoint> p = _stroke.Points;
            while (p.Count - 1 - _next >= PiecePoints)
            {
                var piece = new DrawingVisual();
                Draw(piece, p, _next, _next + PiecePoints, toEnd: false);
                Children.Insert(Children.Count - 1, piece);
                _next += PiecePoints;
            }
            Draw(_tail, p, _next, p.Count - 1, toEnd: true);
            _done = _stroke.IsFinished;
        }

        /// <summary>Curves through points [from, to): each point bends the line between the midpoints beside it.</summary>
        private void Draw(DrawingVisual target, IReadOnlyList<InkPoint> p, int from, int to, bool toEnd)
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
            using DrawingContext dc = target.RenderOpen();
            // A click without movement has no length, and WPF draws nothing for it. Make it a dot.
            if (p.Count == 1 && p[0] == _stroke.Tip || _stroke.IsFinished && p.All(q => q == p[0]))
                dc.DrawEllipse(_pen.Brush, null, At(p[0]), _pen.Thickness / 2, _pen.Thickness / 2);
            else
                dc.DrawGeometry(null, _pen, shape);
        }

        private static Point At(InkPoint p) => new(p.X, p.Y);
        private static Point Middle(InkPoint a, InkPoint b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
    }
}
