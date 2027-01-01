using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Tailspen.App.Recording;

internal sealed record Microphone(string Id, string Name);

/// <summary>
/// Listens to a microphone, or to what the computer plays, on a thread of its own. Windows delivers 48 kHz whatever
/// the device uses. If the device goes away it is tried again every second until this is disposed.
/// </summary>
internal sealed unsafe partial class SoundSource : IDisposable
{
    public const int Rate = 48000;

    /// <summary>Left and right in turns, and when the first of them was heard on the <see cref="Stopwatch"/>'s clock.</summary>
    public delegate void Heard(ReadOnlySpan<float> stereo, TimeSpan at);

    private const int Render = 0, Capture = 1, Console = 0, Active = 1, AnyContext = 23;
    private const uint Silent = 2, TimeUnknown = 4;
    private static readonly Guid EnumeratorClass = new("bcde0395-e52f-467c-8e3d-c4579291692e"), EnumeratorKind = new("a95664d2-9614-4f35-a746-de8db63617e6");
    private static readonly Guid ClientKind = new("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2"), CaptureKind = new("c8adbd64-e71e-48a0-a4de-185c395cd317");

    private readonly string? _microphone;
    private readonly Heard _heard;
    private readonly Thread _thread;
    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _stop;
    private volatile bool _works;
    private float _loudest;

    /// <param name="microphone">Its id, or null for what the computer plays.</param>
    public SoundSource(string? microphone, Heard heard)
    {
        _microphone = microphone;
        _heard = heard;
        _thread = new Thread(Run) { IsBackground = true, Name = microphone is null ? "Computer sound" : "Microphone", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>Done when the device first delivers, or failed with the reason it cannot be opened.</summary>
    public Task Opened => _opened.Task;

    /// <summary>False while the device cannot be reached.</summary>
    public bool Works => _works;

    /// <summary>The loudest sound since the last call, from 0 to 1.</summary>
    public float TakeLevel() => Interlocked.Exchange(ref _loudest, 0);

    private void Run()
    {
        string trouble = "";
        while (!_stop)
        {
            try { Listen(); }
            catch (Exception e)
            {
                if (e.Message != trouble) Log.Write($"{Thread.CurrentThread.Name}: {e.Message}");
                trouble = e.Message;
                _opened.TrySetException(e);
            }
            _works = false;
            for (int i = 0; i < 20 && !_stop; i++) Thread.Sleep(50);
        }
        _opened.TrySetCanceled();
    }

    /// <summary>Returns when it should be opened again, and throws when the device fails.</summary>
    private void Listen()
    {
        nint all = 0, device = 0, client = 0, capture = 0;
        try
        {
            all = Enumerator();
            device = _microphone is null ? Default(all) : ById(all, _microphone);
            string? playing = _microphone is null ? IdOf(device) : null;
            client = Get(device, 3, ClientKind, "Opening the sound device");

            // A microphone is taken as one channel, so a voice on only one side of a stereo input is heard on both.
            short channels = (short)(_microphone is null ? 2 : 1);
            const int ieeeFloat = 3, shared = 0, loopback = 0x20000, convert = unchecked((int)0x80000000), convertWell = 0x08000000;
            var format = new Format { Tag = ieeeFloat, Channels = channels, Rate = Rate, BytesPerSecond = Rate * channels * 4, Block = (short)(channels * 4), Bits = 32 };
            int flags = convert | convertWell | (_microphone is null ? loopback : 0);
            Com.Check(((delegate* unmanaged<nint, int, int, long, long, Format*, Guid*, int>)Com.Method(client, 3))(client, shared, flags, 5_000_000, 0, &format, null), "Opening the sound device");
            fixed (Guid* kind = &CaptureKind)
                Com.Check(((delegate* unmanaged<nint, Guid*, nint*, int>)Com.Method(client, 14))(client, kind, &capture), "Opening the sound device");
            Com.Check(((delegate* unmanaged<nint, int>)Com.Method(client, 10))(client), "Starting the sound device");
            _works = true;
            _opened.TrySetResult();

            var check = Stopwatch.StartNew();
            while (!_stop)
            {
                Thread.Sleep(10);
                while (!_stop && ReadPacket(capture, channels)) { }
                if (playing is null || check.ElapsedMilliseconds < 2000) continue;
                check.Restart();
                nint now = Default(all); // another device may play the sound by now, such as a headset
                string id = IdOf(now);
                Marshal.Release(now);
                if (id != playing) return;
            }
            ((delegate* unmanaged<nint, int>)Com.Method(client, 11))(client);
        }
        finally
        {
            Com.Release(ref capture);
            Com.Release(ref client);
            Com.Release(ref device);
            Com.Release(ref all);
        }
    }

    private bool ReadPacket(nint capture, int channels)
    {
        float* data;
        uint frames, flags;
        long position, time;
        int result = ((delegate* unmanaged<nint, float**, uint*, uint*, long*, long*, int>)Com.Method(capture, 3))(capture, &data, &frames, &flags, &position, &time);
        Com.Check(result, "Listening");
        if (frames == 0) return false; // nothing there, which Windows reports as a kind of success
        float[] stereo = System.Buffers.ArrayPool<float>.Shared.Rent((int)frames * 2);
        float loudest = 0;
        for (int i = 0; i < frames; i++)
            for (int side = 0; side < 2; side++)
            {
                float v = (flags & Silent) != 0 ? 0 : data[i * channels + (channels == 2 ? side : 0)];
                stereo[i * 2 + side] = v;
                loudest = Math.Max(loudest, Math.Abs(v));
            }
        ((delegate* unmanaged<nint, uint, int>)Com.Method(capture, 4))(capture, frames);
        if (loudest > _loudest) Interlocked.Exchange(ref _loudest, loudest);
        // Windows gives the time in 100 ns on the clock that Stopwatch uses.
        TimeSpan at = (flags & TimeUnknown) == 0 ? TimeSpan.FromTicks(time) : Now - TimeSpan.FromSeconds((double)frames / Rate);
        _heard(stereo.AsSpan(0, (int)frames * 2), at);
        System.Buffers.ArrayPool<float>.Shared.Return(stereo);
        return true;
    }

    /// <summary>The clock that all sound and pictures are placed by.</summary>
    public static TimeSpan Now => Stopwatch.GetElapsedTime(0);

    /// <summary>Every microphone that is plugged in, the one Windows uses first.</summary>
    public static IReadOnlyList<Microphone> Microphones()
    {
        List<Microphone> found = [];
        nint all = 0, list = 0;
        try
        {
            all = Enumerator();
            string? usual = null;
            nint first;
            if (((delegate* unmanaged<nint, int, int, nint*, int>)Com.Method(all, 4))(all, Capture, Console, &first) >= 0)
            {
                usual = IdOf(first);
                Marshal.Release(first);
            }
            Com.Check(((delegate* unmanaged<nint, int, int, nint*, int>)Com.Method(all, 3))(all, Capture, Active, &list), "Looking for microphones");
            int count;
            Com.Check(((delegate* unmanaged<nint, int*, int>)Com.Method(list, 3))(list, &count), "Looking for microphones");
            for (int i = 0; i < count; i++)
            {
                nint device;
                if (((delegate* unmanaged<nint, int, nint*, int>)Com.Method(list, 4))(list, i, &device) < 0) continue;
                try
                {
                    var m = new Microphone(IdOf(device), NameOf(device));
                    if (m.Id == usual) found.Insert(0, m);
                    else found.Add(m);
                }
                finally { Marshal.Release(device); }
            }
        }
        catch (COMException e) { Log.Write("Could not look for microphones: " + e.Message); }
        finally
        {
            Com.Release(ref list);
            Com.Release(ref all);
        }
        return found;
    }

    private static nint Enumerator()
    {
        Com.Check(CoCreateInstance(in EnumeratorClass, 0, AnyContext, in EnumeratorKind, out nint all), "Looking for sound devices");
        return all;
    }

    private static nint Default(nint all)
    {
        nint device;
        Com.Check(((delegate* unmanaged<nint, int, int, nint*, int>)Com.Method(all, 4))(all, Render, Console, &device), "Finding what plays the sound");
        return device;
    }

    private static nint ById(nint all, string id)
    {
        nint device;
        fixed (char* text = id)
            Com.Check(((delegate* unmanaged<nint, char*, nint*, int>)Com.Method(all, 5))(all, text, &device), "Finding the microphone");
        return device;
    }

    private static nint Get(nint device, int method, in Guid kind, string what)
    {
        nint made;
        fixed (Guid* k = &kind)
            Com.Check(((delegate* unmanaged<nint, Guid*, int, void*, nint*, int>)Com.Method(device, method))(device, k, AnyContext, null, &made), what);
        return made;
    }

    private static string IdOf(nint device)
    {
        char* text;
        Com.Check(((delegate* unmanaged<nint, char**, int>)Com.Method(device, 5))(device, &text), "Looking for sound devices");
        string id = new(text);
        Marshal.FreeCoTaskMem((nint)text);
        return id;
    }

    private static string NameOf(nint device)
    {
        nint properties;
        if (((delegate* unmanaged<nint, int, nint*, int>)Com.Method(device, 4))(device, 0, &properties) < 0) return "Microphone";
        var key = new PropertyKey { Group = new("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 }; // the friendly name
        var value = new PropertyValue();
        int result = ((delegate* unmanaged<nint, PropertyKey*, PropertyValue*, int>)Com.Method(properties, 5))(properties, &key, &value);
        string? name = result >= 0 && value.Kind == 31 ? Marshal.PtrToStringUni(value.Data) : null;
        PropVariantClear(&value);
        Marshal.Release(properties);
        return name ?? "Microphone";
    }

    /// <summary>After this the device is closed and nothing more is heard.</summary>
    public void Dispose()
    {
        _stop = true;
        if (!_thread.Join(1000)) Log.Write($"{_thread.Name} did not close in time.");
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Format { public short Tag, Channels; public int Rate, BytesPerSecond; public short Block, Bits, Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Group; public int Id; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyValue { public ushort Kind, A, B, C; public nint Data, More; }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid type, nint outer, int context, in Guid kind, out nint made);

    [LibraryImport("ole32.dll")]
    private static partial int PropVariantClear(PropertyValue* value);
}
