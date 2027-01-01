using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>
/// The mouse pointer while drawing: the ink's color and size in the middle of a small sight. It is a real Windows
/// pointer, so it is never behind the hand, as something drawn on the sheet would be.
/// </summary>
internal static class InkCursor
{
    /// <summary>A larger dot would hide what the user points at, so from here on it is a ring.</summary>
    private const double LargestDot = 16;
    private const uint EraserColor = 0xFFFFFF;

    private static readonly Dictionary<(uint Color, int Size, bool Outline), Cursor> Made = [];

    /// <param name="size">In physical pixels, like the ink, so it is never scaled.</param>
    public static Cursor For(Tool tool, uint color, double size)
    {
        if (tool == Tool.Text) return Cursors.IBeam;
        // These show their real size as an outline on the sheet.
        if (tool is Tool.Eraser) return Get(EraserColor, 4, outline: false);
        if (tool is not (Tool.Pen or Tool.Arrow or Tool.Line or Tool.Box or Tool.Ellipse)) return Get(color, 6, outline: false);
        return Get(color, (int)Math.Clamp(Math.Round(size), 4, 40), outline: size > LargestDot);
    }

    private static Cursor Get(uint color, int size, bool outline)
    {
        if (Made.TryGetValue((color, size, outline), out Cursor? cursor)) return cursor;
        // Windows still holds the ones in use. The others free themselves once nothing refers to them.
        if (Made.Count >= 64) Made.Clear();
        try { cursor = Make(color, size, outline); }
        catch (Exception e) when (e is ExternalException or ArgumentException)
        {
            Log.Write("The pointer could not be made: " + e);
            cursor = Cursors.Cross;
        }
        return Made[(color, size, outline)] = cursor;
    }

    private static Cursor Make(uint color, double size, bool outline)
    {
        const double gap = 3, tick = 6;
        double radius = size / 2;
        int half = (int)Math.Ceiling(radius + gap + tick + 2), side = 2 * half + 1;
        var middle = new Point(half + 0.5, half + 0.5);
        Brush ink = Theme.Ink(color), dark = Theme.Ink(0x0E1012);
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            foreach ((Brush brush, double width) in new[] { (dark, 3.4), (Brushes.White, 1.4) })
            {
                var pen = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                foreach (Vector way in new Vector[] { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) })
                    dc.DrawLine(pen, middle + way * (radius + gap), middle + way * (radius + gap + tick));
            }
            if (outline)
            {
                dc.DrawEllipse(null, new Pen(dark, 4), middle, radius, radius);
                dc.DrawEllipse(null, new Pen(ink, 2), middle, radius, radius);
                dc.DrawEllipse(ink, new Pen(dark, 1), middle, 2, 2);
            }
            else
            {
                dc.DrawEllipse(dark, null, middle, radius + 2, radius + 2);
                dc.DrawEllipse(Brushes.White, null, middle, radius + 1, radius + 1);
                dc.DrawEllipse(ink, null, middle, radius, radius);
            }
        }
        var picture = new RenderTargetBitmap(side, side, 96, 96, PixelFormats.Pbgra32);
        picture.Render(visual);
        // Windows wants the color without the transparency worked into it.
        var plain = new FormatConvertedBitmap(picture, PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[side * side * 4];
        plain.CopyPixels(pixels, side * 4, 0);

        int maskRow = (side + 15) / 16 * 2; // one bit per pixel, rows end on 16 bits
        nint colors = Native.CreateBitmap(side, side, 1, 32, pixels), mask = Native.CreateBitmap(side, side, 1, 1, new byte[maskRow * side]);
        try
        {
            var info = new Native.ICONINFO { IsIcon = 0, X = half, Y = half, Mask = mask, Colors = colors };
            nint handle = Native.CreateIconIndirect(info);
            if (handle == 0) throw new System.ComponentModel.Win32Exception();
            return CursorInteropHelper.Create(new PointerHandle(handle));
        }
        finally
        {
            Native.DeleteObject(colors);
            Native.DeleteObject(mask);
        }
    }

    private sealed class PointerHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public PointerHandle(nint handle) : base(ownsHandle: true) => SetHandle(handle);
        protected override bool ReleaseHandle() => Native.DestroyIcon(handle); // also right for pointers made this way
    }
}
