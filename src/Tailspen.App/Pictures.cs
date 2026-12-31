using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using Tailspen.Core;

namespace Tailspen.App;

internal static class Pictures
{
    /// <summary>Saves without holding up the interface. The picture must be frozen.</summary>
    /// <returns>The file, or null if it could not be saved.</returns>
    public static Task<string?> SaveAsync(BitmapSource picture, string folder, string name) => Task.Run(() =>
    {
        try
        {
            Directory.CreateDirectory(folder);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(picture));
            using FileStream file = CreateNew(folder, name);
            png.Save(file);
            return file.Name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Write("Could not save a picture: " + e);
            return null;
        }
    });

    /// <summary>Never opens an existing file, even one that another save creates at this moment.</summary>
    private static FileStream CreateNew(string folder, string name)
    {
        for (int i = 1; ; i++)
        {
            string path = Path.Combine(folder, i == 1 ? $"{name}.png" : $"{name} ({i}).png");
            try { return new FileStream(path, FileMode.CreateNew); }
            catch (IOException) when (File.Exists(path)) { }
        }
    }

    public static bool Copy(BitmapSource picture)
    {
        try
        {
            Clipboard.SetImage(picture);
            return true;
        }
        catch (ExternalException e) // another app is holding the clipboard
        {
            Log.Write("Could not copy a picture: " + e.Message);
            return false;
        }
    }
}

/// <summary>Lets the user drag out an area of the screen as it was when the screenshot was asked for.</summary>
internal sealed class RegionPicker
{
    private readonly List<ScreenWindow> _windows = [];
    private readonly Action<BitmapSource?> _finished;
    private InkPoint? _start;
    private bool _done;

    /// <param name="finished">Gets the picture, or null if the user backed out.</param>
    public RegionPicker(IEnumerable<(Int32Rect Monitor, BitmapSource Picture)> screens, Action<BitmapSource?> finished)
    {
        _finished = finished;
        foreach ((Int32Rect monitor, BitmapSource picture) in screens)
        {
            ScreenWindow w = ScreenWindow.Still(monitor, picture);
            w.Ink.ShowSelection(null);
            w.Pressed += p => _start = p;
            w.Moved += p => { if (_start is { } from) w.Ink.ShowSelection(Area(from, p, monitor)); };
            w.Released += p => Choose(p, monitor, picture);
            w.Interrupted += Cancel;
            w.ShowCloaked(false);
            _windows.Add(w);
        }
    }

    public void Cancel() => Finish(null);

    private void Choose(InkPoint end, Int32Rect monitor, BitmapSource picture)
    {
        if (_start is not { } from) return;
        Rect area = Area(from, end, monitor);
        // A click without a drag takes the whole monitor.
        if (area.Width < 6 || area.Height < 6)
        {
            Finish(picture);
            return;
        }
        var part = new CroppedBitmap(picture, new Int32Rect((int)area.X - monitor.X, (int)area.Y - monitor.Y, (int)area.Width, (int)area.Height));
        Finish(Theme.Frozen(part));
    }

    private void Finish(BitmapSource? picture)
    {
        if (_done) return;
        _done = true;
        foreach (ScreenWindow w in _windows) w.Close();
        _finished(picture);
    }

    private static Rect Area(InkPoint a, InkPoint b, Int32Rect monitor)
    {
        var r = new Rect(new Point(Math.Round(a.X), Math.Round(a.Y)), new Point(Math.Round(b.X), Math.Round(b.Y)));
        r.Intersect(new Rect(monitor.X, monitor.Y, monitor.Width, monitor.Height));
        return r.IsEmpty ? new Rect(a.X, a.Y, 0, 0) : r;
    }
}
