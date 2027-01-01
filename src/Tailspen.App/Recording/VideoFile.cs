using System.Runtime.InteropServices;
using Tailspen.Core.Recording;

namespace Tailspen.App.Recording;

/// <summary>
/// Writes an MP4 with the encoders that come with Windows: H.264 for the picture and AAC for the sound. The file is
/// written in short pieces that each stand alone, so it can be rescued if the program ends in the middle.
/// </summary>
internal sealed unsafe partial class VideoFile : IDisposable
{
    public const int SoundRate = SoundSource.Rate, Channels = SoundMixer.Channels;

    private readonly int _width, _height;
    private readonly int _video, _sound;
    private nint _writer, _manager;
    private bool _closed;

    /// <param name="fromWidth">Of the pictures handed in. Windows makes them smaller if the video is.</param>
    /// <param name="useCard">Encode on the graphics card, if it can.</param>
    public VideoFile(string path, Graphics graphics, int fromWidth, int fromHeight, VideoFormat format, bool useCard)
    {
        (_width, _height) = (fromWidth, fromHeight);
        Com.Check(MFStartup(0x20070, 0), "Starting the encoder");
        try { Open(path, graphics, format, useCard, out _video, out _sound); }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Open(string path, Graphics graphics, VideoFormat format, bool useCard, out int video, out int soundTrack)
    {
        nint options = Attributes();
        Set(options, Kind.Container, Kind.PiecesMp4);
        if (useCard)
        {
            Com.Check(MFCreateDXGIDeviceManager(out int token, out _manager), "Starting the encoder");
            Com.Check(((delegate* unmanaged<nint, nint, int, int>)Com.Method(_manager, 7))(_manager, graphics.Device, token), "Starting the encoder");
            fixed (Guid* key = &Kind.Manager)
                Com.Check(((delegate* unmanaged<nint, Guid*, nint, int>)Com.Method(options, 27))(options, key, _manager), "Starting the encoder");
            Set(options, Kind.UseHardware, 1);
        }
        Com.Check(MFCreateSinkWriterFromURL(path, 0, options, out _writer), "Creating the video file");
        Com.Release(ref options);

        nint to = Picture(Kind.H264, format.Width, format.Height);
        Set(to, Kind.BitRate, format.BitsPerSecond);
        Set(to, Kind.Profile, 100); // High
        Set(to, Kind.Matrix, 1);    // the colors of HD video, in the range video players expect
        Set(to, Kind.Primaries, 2);
        Set(to, Kind.Transfer, 5);
        Set(to, Kind.Range, 2);
        video = AddStream(to);
        nint from = Picture(Kind.Rgb32, _width, _height);
        Set(from, Kind.Stride, _width * 4);
        Set(from, Kind.Range, 1);
        nint how = Attributes();
        Set(how, Kind.RateControl, 1); // more for what moves, less for what stands still
        Set(how, Kind.MaxBitRate, format.BitsPerSecond * 2);
        Set(how, Kind.KeyPictureEvery, VideoFormat.FramesPerSecond * 2);
        SetInput(video, from, how);

        nint voice = Sound(Kind.Aac);
        Set(voice, Kind.BytesPerSecond, 20000);
        soundTrack = AddStream(voice);
        nint plain = Sound(Kind.Pcm);
        Set(plain, Kind.BytesPerSecond, SoundRate * Channels * 2);
        Set(plain, Kind.BlockSize, Channels * 2);
        SetInput(soundTrack, plain, 0);

        Com.Check(((delegate* unmanaged<nint, int>)Com.Method(_writer, 5))(_writer), "Starting the encoder");
    }

    /// <param name="picture">Must not be changed afterwards: the encoder reads it later.</param>
    /// <param name="slot">Counts pictures from the start of the video. Where one is left out, Windows repeats the one before.</param>
    public void WritePicture(nint picture, long slot)
    {
        fixed (Guid* kind = &Graphics.Texture)
        {
            Com.Check(MFCreateDXGISurfaceBuffer(kind, picture, 0, 0, out nint buffer), "Writing a picture");
            SetLength(buffer, _width * _height * 4);
            Write(_video, buffer, TimeSpan.FromTicks(slot * TimeSpan.TicksPerSecond / VideoFormat.FramesPerSecond), TimeSpan.FromSeconds(1.0 / VideoFormat.FramesPerSecond));
        }
    }

    public void WriteSound(ReadOnlySpan<short> samples, TimeSpan at)
    {
        int bytes = samples.Length * 2;
        Com.Check(MFCreateMemoryBuffer(bytes, out nint buffer), "Writing sound");
        byte* memory;
        Com.Check(((delegate* unmanaged<nint, byte**, int*, int*, int>)Com.Method(buffer, 3))(buffer, &memory, null, null), "Writing sound");
        samples.CopyTo(new Span<short>(memory, samples.Length));
        ((delegate* unmanaged<nint, int>)Com.Method(buffer, 4))(buffer);
        SetLength(buffer, bytes);
        Write(_sound, buffer, at, TimeSpan.FromSeconds((double)samples.Length / Channels / SoundRate));
    }

    public void Finish() => Com.Check(((delegate* unmanaged<nint, int>)Com.Method(_writer, 11))(_writer), "Finishing the video file");

    private void Write(int stream, nint buffer, TimeSpan at, TimeSpan length)
    {
        Com.Check(MFCreateSample(out nint sample), "Writing the video file");
        ((delegate* unmanaged<nint, nint, int>)Com.Method(sample, 42))(sample, buffer);
        ((delegate* unmanaged<nint, long, int>)Com.Method(sample, 36))(sample, at.Ticks); // both count in 100 ns
        ((delegate* unmanaged<nint, long, int>)Com.Method(sample, 38))(sample, length.Ticks);
        int result = ((delegate* unmanaged<nint, int, nint, int>)Com.Method(_writer, 6))(_writer, stream, sample);
        Marshal.Release(sample);
        Marshal.Release(buffer);
        Com.Check(result, "Writing the video file");
    }

    private static void SetLength(nint buffer, int bytes) => ((delegate* unmanaged<nint, int, int>)Com.Method(buffer, 6))(buffer, bytes);

    private int AddStream(nint type)
    {
        int index;
        int result = ((delegate* unmanaged<nint, nint, int*, int>)Com.Method(_writer, 3))(_writer, type, &index);
        Marshal.Release(type);
        Com.Check(result, "Choosing the video format");
        return index;
    }

    private void SetInput(int stream, nint type, nint how)
    {
        int result = ((delegate* unmanaged<nint, int, nint, nint, int>)Com.Method(_writer, 4))(_writer, stream, type, how);
        Marshal.Release(type);
        if (how != 0) Marshal.Release(how);
        Com.Check(result, "Choosing an encoder");
    }

    private static nint Attributes()
    {
        Com.Check(MFCreateAttributes(out nint made, 4), "Starting the encoder");
        return made;
    }

    private static nint Picture(Guid format, int width, int height)
    {
        Com.Check(MFCreateMediaType(out nint type), "Choosing the video format");
        Set(type, Kind.Major, Kind.Video);
        Set(type, Kind.Format, format);
        Set(type, Kind.Size, (long)width << 32 | (uint)height);
        Set(type, Kind.Rate, (long)VideoFormat.FramesPerSecond << 32 | 1);
        Set(type, Kind.PixelShape, 1L << 32 | 1);
        Set(type, Kind.Interlace, 2); // whole pictures
        return type;
    }

    private static nint Sound(Guid format)
    {
        Com.Check(MFCreateMediaType(out nint type), "Choosing the sound format");
        Set(type, Kind.Major, Kind.Audio);
        Set(type, Kind.Format, format);
        Set(type, Kind.ChannelCount, Channels);
        Set(type, Kind.SampleRate, SoundRate);
        Set(type, Kind.SampleBits, 16);
        return type;
    }

    private static void Set(nint of, in Guid key, int value)
    {
        fixed (Guid* k = &key) ((delegate* unmanaged<nint, Guid*, int, int>)Com.Method(of, 21))(of, k, value);
    }

    private static void Set(nint of, in Guid key, long value)
    {
        fixed (Guid* k = &key) ((delegate* unmanaged<nint, Guid*, long, int>)Com.Method(of, 22))(of, k, value);
    }

    private static void Set(nint of, in Guid key, in Guid value)
    {
        fixed (Guid* k = &key, v = &value) ((delegate* unmanaged<nint, Guid*, Guid*, int>)Com.Method(of, 24))(of, k, v);
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        Com.Release(ref _writer);
        Com.Release(ref _manager);
        MFShutdown();
    }

    /// <summary>Names from the Windows SDK: mfapi.h, mfidl.h, mfreadwrite.h and codecapi.h.</summary>
    private static class Kind
    {
        public static readonly Guid
            Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Format = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
            Size = new("1652c33d-d6b2-4012-b834-72030849a37d"), Rate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"),
            PixelShape = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"), Interlace = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"),
            Stride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"), BitRate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"),
            Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036"), Matrix = new("3e23d450-2c75-4d25-a00e-b91670d12327"),
            Primaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935"), Transfer = new("5fb0fce9-be5c-4935-a811-ec838f8eed93"),
            Range = new("c21b8ee5-b956-4071-8daf-325edf5cab11"),
            ChannelCount = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"), SampleRate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),
            SampleBits = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), BytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731"),
            BlockSize = new("322de230-9eeb-43bd-ab7a-ff412251541d"),
            Video = new("73646976-0000-0010-8000-00aa00389b71"), Audio = new("73647561-0000-0010-8000-00aa00389b71"),
            H264 = new("34363248-0000-0010-8000-00aa00389b71"), Rgb32 = new("00000016-0000-0010-8000-00aa00389b71"),
            Aac = new("00001610-0000-0010-8000-00aa00389b71"), Pcm = new("00000001-0000-0010-8000-00aa00389b71"),
            Container = new("150ff23f-4abc-478b-ac4f-e1916fba1cca"), PiecesMp4 = new("9ba876f1-419f-4b77-a1e0-35959d9d4004"),
            Manager = new("ec822da2-e1e9-4b29-a0d8-563c719f5269"), UseHardware = new("a634a91c-822b-41b9-a494-4de4643612b0"),
            RateControl = new("1c0608e9-370c-4710-8a58-cb6181c42423"), MaxBitRate = new("9651eae4-39b9-4ebf-85ef-d7f444ec7465"),
            KeyPictureEvery = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    }

    [LibraryImport("mfplat.dll")] private static partial int MFStartup(int version, int flags);
    [LibraryImport("mfplat.dll")] private static partial int MFShutdown();
    [LibraryImport("mfplat.dll")] private static partial int MFCreateAttributes(out nint made, int size);
    [LibraryImport("mfplat.dll")] private static partial int MFCreateMediaType(out nint made);
    [LibraryImport("mfplat.dll")] private static partial int MFCreateSample(out nint made);
    [LibraryImport("mfplat.dll")] private static partial int MFCreateMemoryBuffer(int bytes, out nint made);
    [LibraryImport("mfplat.dll")] private static partial int MFCreateDXGISurfaceBuffer(Guid* kind, nint surface, int index, int upsideDown, out nint made);
    [LibraryImport("mfplat.dll")] private static partial int MFCreateDXGIDeviceManager(out int token, out nint made);
    [LibraryImport("mfreadwrite.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MFCreateSinkWriterFromURL(string path, nint stream, nint options, out nint made);
}
