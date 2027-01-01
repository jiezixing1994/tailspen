using System.Runtime.InteropServices;
using Windows.Graphics.DirectX.Direct3D11;

namespace Tailspen.App.Recording;

/// <summary>The graphics card, as far as recording needs it: pictures that stay there and copies between them.</summary>
internal sealed unsafe partial class Graphics : IDisposable
{
    private static readonly Guid DxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");
    private static readonly Guid SurfaceAccess = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");
    public static readonly Guid Texture = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private nint _device, _context;

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription { public int Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccess, Misc; }

    public Graphics()
    {
        const int hardware = 1, software = 5, forWindows = 0x20, forVideo = 0x800, sdk = 7;
        int result = D3D11CreateDevice(0, hardware, 0, forWindows | forVideo, 0, 0, sdk, out _device, out _, out _context);
        if (result < 0) // no usable graphics card, as in a virtual machine
        {
            IsSoftware = true;
            Com.Check(D3D11CreateDevice(0, software, 0, forWindows, 0, 0, sdk, out _device, out _, out _context), "Opening the graphics card");
        }
        // The screen copy and the encoder use it from threads of their own.
        nint threads = Com.As(_device, Multithread, "Sharing the graphics card");
        ((delegate* unmanaged<nint, int, int>)Com.Method(threads, 5))(threads, 1);
        Marshal.Release(threads);

        nint dxgi = Com.As(_device, DxgiDevice, "Opening the graphics card");
        int made = CreateDirect3D11DeviceFromDXGIDevice(dxgi, out nint shared);
        Marshal.Release(dxgi);
        Com.Check(made, "Opening the graphics card");
        ForWindows = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(shared);
        Marshal.Release(shared);
    }

    public bool IsSoftware { get; }
    public nint Device => _device;
    public IDirect3DDevice ForWindows { get; }

    /// <summary>An empty picture with 8 bits each of blue, green, red and alpha.</summary>
    public nint CreatePicture(int width, int height)
    {
        const int bgra = 87, shaderAndTarget = 0x8 | 0x20;
        var d = new TextureDescription { Width = width, Height = height, MipLevels = 1, ArraySize = 1, Format = bgra, SampleCount = 1, BindFlags = shaderAndTarget };
        nint made;
        Com.Check(((delegate* unmanaged<nint, TextureDescription*, void*, nint*, int>)Com.Method(_device, 5))(_device, &d, null, &made), "Making a picture");
        return made;
    }

    /// <summary>Copies the top left part of one picture onto another.</summary>
    public void Copy(nint from, nint to, int width, int height)
    {
        int* box = stackalloc int[] { 0, 0, 0, width, height, 1 };
        ((delegate* unmanaged<nint, nint, int, int, int, int, nint, int, int*, void>)Com.Method(_context, 46))(_context, to, 0, 0, 0, 0, from, 0, box);
    }

    /// <summary>The picture behind a captured frame. Release it.</summary>
    public static nint PictureOf(IDirect3DSurface surface)
    {
        nint access = Com.As(((WinRT.IWinRTObject)surface).NativeObject.ThisPtr, SurfaceAccess, "Reading the screen");
        nint picture;
        fixed (Guid* kind = &Texture)
        {
            int result = ((delegate* unmanaged<nint, Guid*, nint*, int>)Com.Method(access, 3))(access, kind, &picture);
            Marshal.Release(access);
            Com.Check(result, "Reading the screen");
        }
        return picture;
    }

    public void Dispose()
    {
        ForWindows.Dispose();
        Com.Release(ref _context);
        Com.Release(ref _device);
    }

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(nint adapter, int kind, nint module, int flags, nint levels, int levelCount, int sdk, out nint device, out int level, out nint context);

    [LibraryImport("d3d11.dll")]
    private static partial int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);
}
