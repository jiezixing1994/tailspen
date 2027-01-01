namespace Tailspen.Core;

public enum DockEdge { Top, Bottom, Left, Right }

/// <summary>A rectangle in physical screen pixels.</summary>
public readonly record struct Area(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

/// <summary>Where the toolbar goes. Kept apart from the window so it can be tested.</summary>
public static class Docking
{
    public static bool IsUpright(this DockEdge edge) => edge is DockEdge.Left or DockEdge.Right;

    /// <summary>The edge a toolbar dragged to this mouse position snaps to, or null in the middle of the screen.</summary>
    public static DockEdge? EdgeNear(InkPoint mouse, Area screen, double zone)
    {
        (DockEdge Edge, double Distance) nearest = new[]
        {
            (DockEdge.Top, mouse.Y - screen.Y), (DockEdge.Bottom, screen.Bottom - mouse.Y),
            (DockEdge.Left, mouse.X - screen.X), (DockEdge.Right, screen.Right - mouse.X),
        }.MinBy(e => e.Item2);
        return nearest.Distance <= zone ? nearest.Edge : null;
    }

    /// <summary>
    /// The edge a toolbar turns its back to: options and growing icons go the other way. A toolbar in the
    /// middle of the screen uses the nearer side, so its options have room.
    /// </summary>
    public static DockEdge Back(DockEdge? docked, bool upright, InkPoint center, Area screen) => docked ?? (upright
        ? center.X < screen.X + screen.Width / 2 ? DockEdge.Left : DockEdge.Right
        : center.Y < screen.Y + screen.Height / 2 ? DockEdge.Top : DockEdge.Bottom);

    /// <summary>
    /// The window's top left corner. The bar stays where it is when options make the window larger, and the
    /// window stays inside the screen.
    /// </summary>
    /// <param name="center">The middle of the bar. At an edge only the position along that edge counts.</param>
    /// <param name="depth">From the window's back to the middle of the bar.</param>
    public static InkPoint Corner(DockEdge back, bool docked, InkPoint center, double depth, double width, double height, Area screen)
    {
        double x = back switch
        {
            DockEdge.Left => docked ? screen.X : center.X - depth,
            DockEdge.Right => docked ? screen.Right - width : center.X + depth - width,
            _ => center.X - width / 2,
        };
        double y = back switch
        {
            DockEdge.Top => docked ? screen.Y : center.Y - depth,
            DockEdge.Bottom => docked ? screen.Bottom - height : center.Y + depth - height,
            _ => center.Y - height / 2,
        };
        return new(Math.Clamp(x, screen.X, Math.Max(screen.X, screen.Right - width)), Math.Clamp(y, screen.Y, Math.Max(screen.Y, screen.Bottom - height)));
    }
}
