using System.Runtime.InteropServices;

namespace Tailspen.App.Recording;

/// <summary>
/// Calls Windows objects by their place in the method table, in the order the Windows SDK headers declare them.
/// This is how the recorder reaches the parts of Windows that .NET has no types for, without an extra library.
/// </summary>
internal static unsafe class Com
{
    public static void* Method(nint of, int place) => (*(void***)of)[place];

    /// <summary>Throws if Windows reported an error.</summary>
    public static void Check(int result, string what)
    {
        if (result < 0) throw new COMException($"{what} failed (0x{result:X8}).", result);
    }

    /// <summary>The same object seen as another interface. Release it too.</summary>
    public static nint As(nint of, in Guid kind, string what)
    {
        Check(Marshal.QueryInterface(of, in kind, out nint found), what);
        return found;
    }

    public static void Release(ref nint of)
    {
        if (of != 0) Marshal.Release(of);
        of = 0;
    }
}
