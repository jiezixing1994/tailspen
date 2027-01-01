namespace Tailspen.Core.Recording;

/// <summary>The size and quality of a video.</summary>
public readonly record struct VideoFormat(int Width, int Height, int BitsPerSecond)
{
    public const int FramesPerSecond = 30;

    /// <summary>The picture of a screen, made smaller if needed but never larger, in the same shape.</summary>
    /// <param name="small">For sending, instead of keeping small text sharp.</param>
    public static VideoFormat For(int width, int height, bool small)
    {
        (double longest, double shortest) = small ? (1280.0, 720.0) : (2560, 1440);
        double fit = Math.Min(1, Math.Min(longest / Math.Max(width, height), shortest / Math.Min(width, height)));
        int w = Even(width * fit), h = Even(height * fit);
        // The most it may use. A screen that stands still needs far less.
        double perPixel = small ? 1.1 : 2.9;
        return new(w, h, (int)Math.Clamp(w * h * perPixel, 400_000, 12_000_000));

        static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2); // the encoder needs even numbers
    }

    /// <summary>The most a minute can take, in megabytes, with its sound.</summary>
    public double MegabytesPerMinute => (BitsPerSecond + 160_000) * 60.0 / 8 / 1_000_000;
}
