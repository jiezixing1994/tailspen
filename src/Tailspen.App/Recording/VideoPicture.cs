using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;

namespace Tailspen.App.Recording;

/// <summary>A picture out of a finished video, so the self-check can prove what is in it.</summary>
internal sealed class VideoPicture(byte[] pixels, int width, int height)
{
    /// <param name="x">From 0 at the left to 1 at the right.</param>
    public uint At(double x, double y)
    {
        int i = ((int)(y * height) * width + (int)(x * width)) * 4; // blue, green, red, alpha
        return (uint)(pixels[i + 2] << 16 | pixels[i + 1] << 8 | pixels[i]);
    }

    public static IEnumerable<VideoPicture> Read(string file, TimeSpan length, TimeSpan step)
    {
        var video = new MediaComposition();
        video.Clips.Add(MediaClip.CreateFromFileAsync(StorageFile.GetFileFromPathAsync(file).AsTask().Result).AsTask().Result);
        for (TimeSpan at = step; at < length - step; at += step)
        {
            using ImageStream picture = video.GetThumbnailAsync(at, 0, 0, VideoFramePrecision.NearestFrame).AsTask().Result;
            BitmapDecoder decoder = BitmapDecoder.CreateAsync(picture).AsTask().Result;
            PixelDataProvider pixels = decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask().Result;
            yield return new(pixels.DetachPixelData(), (int)decoder.PixelWidth, (int)decoder.PixelHeight);
        }
    }
}
