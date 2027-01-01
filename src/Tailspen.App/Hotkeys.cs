using System.Windows.Interop;
using System.Windows.Threading;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>Turns a key's place on the keyboard into what Windows and the user call it.</summary>
internal static class Keyboard
{
    // The "extended" forms keep the arrow keys apart from the number pad.
    private const uint VirtualKeyToScanCode = 4, ScanCodeToVirtualKey = 3;

    public static uint VirtualKey(this KeyChoice key) => Native.MapVirtualKey(key.ScanCode, ScanCodeToVirtualKey);
    public static uint ScanCode(int virtualKey) => Native.MapVirtualKey((uint)virtualKey, VirtualKeyToScanCode);

    public static uint Modifiers(this KeyChoice key) =>
        (key.Ctrl ? Native.MOD_CONTROL : 0) | (key.Shift ? Native.MOD_SHIFT : 0) | (key.Alt ? Native.MOD_ALT : 0);

    /// <summary>The name printed on this keyboard, such as "Ctrl + `".</summary>
    public static unsafe string Name(this KeyChoice key)
    {
        char* buffer = stackalloc char[64];
        int place = (int)((key.ScanCode & 0xFF) << 16 | (key.ScanCode > 0xFF ? 1u << 24 : 0));
        int length = Native.GetKeyNameText(place, buffer, 64);
        string name = length > 0 ? new string(buffer, 0, length) : $"key {key.ScanCode:X2}";
        return (key.Ctrl ? "Ctrl + " : "") + (key.Shift ? "Shift + " : "") + (key.Alt ? "Alt + " : "") + name;
    }
}

/// <summary>
/// System-wide hotkeys. Uses RegisterHotKey rather than a keyboard hook, so tailspen never sees any
/// other key the user types.
/// </summary>
internal sealed class Hotkeys : IDisposable
{
    private readonly HwndSource _receiver = new(new HwndSourceParameters("tailspen hotkeys") { ParentWindow = Native.HWND_MESSAGE, WindowStyle = 0 });
    private readonly Dictionary<int, Action> _actions = [];
    private readonly DispatcherTimer _releaseCheck = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(10) };
    private int _heldKey;
    private Action? _onRelease;

    public Hotkeys()
    {
        _receiver.AddHook((nint _, int message, nint id, nint _, ref bool handled) =>
        {
            if (message == Native.WM_HOTKEY && _actions.TryGetValue((int)id, out Action? action))
            {
                handled = true;
                action();
            }
            return 0;
        });
        _releaseCheck.Tick += (_, _) => CheckRelease();
    }

    /// <summary>Returns false if another app already owns the key.</summary>
    public bool Add(Command command, KeyChoice key, Action pressed) => Add(IdOf(command), key.Modifiers(), key.VirtualKey(), pressed);

    /// <summary>A second key for something, by its letter instead of its place. Left out if it is already in use.</summary>
    public void AddExtra(int number, uint modifiers, uint virtualKey, Action pressed) => Add(FirstExtra + number, modifiers, virtualKey, pressed);

    public void RemoveExtras()
    {
        foreach (int id in _actions.Keys.Where(id => id >= FirstExtra).ToArray()) Remove(id);
    }

    private const int FirstExtra = 1000;

    // The command is the id. Reusing it matters: Windows only accepts ids below 0xC000.
    private static int IdOf(Command command) => (int)command + 1;

    private bool Add(int id, uint modifiers, uint virtualKey, Action pressed)
    {
        if (!Native.RegisterHotKey(_receiver.Handle, id, Native.MOD_NOREPEAT | modifiers, virtualKey)) return false;
        _actions[id] = pressed;
        return true;
    }

    /// <summary>
    /// Adds a key that also reports its release. RegisterHotKey only reports the press, so the key is
    /// checked every few milliseconds until it is up. If an app running as administrator is in front,
    /// Windows hides the key and the release comes at once, so a hold acts as a tap.
    /// </summary>
    public bool AddHold(Command command, KeyChoice key, Action pressed, Action released) => Add(command, key, () =>
    {
        _heldKey = (int)key.VirtualKey();
        _onRelease = released;
        pressed();
        _releaseCheck.Start();
    });

    public void Remove(Command command) => Remove(IdOf(command));

    private void Remove(int id)
    {
        if (_actions.Remove(id)) Native.UnregisterHotKey(_receiver.Handle, id);
    }

    public void RemoveAll()
    {
        foreach (int id in _actions.Keys.ToArray()) Remove(id);
    }

    private void CheckRelease()
    {
        if ((Native.GetAsyncKeyState(_heldKey) & 0x8000) != 0) return;
        _releaseCheck.Stop();
        _onRelease?.Invoke();
    }

    public void Dispose()
    {
        _releaseCheck.Stop();
        RemoveAll();
        _receiver.Dispose();
    }
}
