using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Security.Authorization.AppCapabilityAccess;

namespace Tailspen.App.Recording;

/// <summary>
/// The newest picture of one monitor, with the mouse pointer. Windows leaves out the windows that ask for it,
/// which is how the toolbar stays out of the video.
/// </summary>
internal sealed unsafe partial class ScreenSource : IDisposable
{
    private static readonly Guid ItemMaker = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid Item = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");

    private readonly Graphics _graphics;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private readonly GraphicsCaptureItem _item;
    private readonly Lock _gate = new();
    private nint _newest;
    private volatile int _pictures;
    private volatile bool _ended;
    private bool _closed;

    public ScreenSource(Graphics graphics, nint monitor)
    {
        _graphics = graphics;
        _item = ItemFor(monitor);
        (Width, Height) = (_item.Size.Width, _item.Size.Height);
        _newest = graphics.CreatePicture(Width, Height);
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(graphics.ForWindows, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _item.Size);
        _pool.FrameArrived += (pool, _) => Take(pool);
        _item.Closed += (_, _) => _ended = true;
        _session = _pool.CreateCaptureSession(_item);
        HideBorder(_session);
        _session.StartCapture();
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>Counts up with every new picture.</summary>
    public int Pictures => _pictures;

    /// <summary>The monitor is gone or has another size.</summary>
    public bool HasEnded => _ended;

    /// <summary>Copies the top left part of the newest picture, which is all of it but for an odd last line.</summary>
    public void CopyTo(nint picture, int width, int height)
    {
        lock (_gate)
            if (!_closed) _graphics.Copy(_newest, picture, width, height);
    }

    private void Take(Direct3D11CaptureFramePool pool)
    {
        lock (_gate)
        {
            if (_closed) return;
            using Direct3D11CaptureFrame? frame = pool.TryGetNextFrame();
            if (frame is null) return;
            if (frame.ContentSize.Width != Width || frame.ContentSize.Height != Height)
            {
                _ended = true;
                return;
            }
            nint picture = Graphics.PictureOf(frame.Surface);
            _graphics.Copy(picture, _newest, Width, Height);
            Marshal.Release(picture);
            _pictures++;
        }
    }

    private static GraphicsCaptureItem ItemFor(nint monitor)
    {
        const string name = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Com.Check(WindowsCreateString(name, name.Length, out nint text), "Opening the screen");
        int found = RoGetActivationFactory(text, in ItemMaker, out nint maker);
        WindowsDeleteString(text);
        Com.Check(found, "Opening the screen");
        nint item;
        fixed (Guid* kind = &Item)
        {
            int made = ((delegate* unmanaged<nint, nint, Guid*, nint*, int>)Com.Method(maker, 4))(maker, monitor, kind, &item);
            Marshal.Release(maker);
            Com.Check(made, "Opening the screen");
        }
        GraphicsCaptureItem result = GraphicsCaptureItem.FromAbi(item);
        Marshal.Release(item);
        return result;
    }

    /// <summary>
    /// Windows 11 can leave out the yellow frame it draws around a recorded monitor. Older versions always draw it. A
    /// screen that is frozen meanwhile would keep it, see <see cref="Screens.WithoutFrame"/>.
    /// </summary>
    private static void HideBorder(GraphicsCaptureSession session)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348)) return;
        try
        {
            // Without asking first, Windows accepts the setting but ignores it.
            Task<AppCapabilityAccessStatus> asked = GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless).AsTask();
            if (asked.Wait(2000) && asked.Result != AppCapabilityAccessStatus.Allowed) Log.Write($"Windows keeps its frame around the recorded screen: {asked.Result}.");
            session.IsBorderRequired = false;
        }
        catch (Exception e) { Log.Write("Windows keeps its frame around the recorded screen: " + e.Message); } // only looks
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
            Com.Release(ref _newest);
        }
        _session.Dispose(); // outside the lock: these wait for a picture that is being taken
        _pool.Dispose();
    }

    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WindowsCreateString(string text, int length, out nint made);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(nint text);

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(nint name, in Guid kind, out nint factory);
}
