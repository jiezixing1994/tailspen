using System.Windows.Interop;
using System.Windows.Threading;

namespace Tailspen.App;

/// <summary>A key by its place on the keyboard, so the layout stays under the left hand in any language.</summary>
/// <param name="ScanCode">The key's position. 0x29 is the key above Tab.</param>
internal readonly record struct KeyChoice(uint ScanCode, bool Ctrl = false)
{
    private const uint ScanCodeToVirtualKey = 1; // MAPVK_VSC_TO_VK

    public uint VirtualKey => Native.MapVirtualKey(ScanCode, ScanCodeToVirtualKey);

    /// <summary>The name printed on this keyboard.</summary>
    public override unsafe string ToString()
    {
        char* buffer = stackalloc char[64];
        int length = Native.GetKeyNameText((int)(ScanCode << 16), buffer, 64);
        string name = length > 0 ? new string(buffer, 0, length) : $"key {ScanCode:X2}";
        return Ctrl ? $"Ctrl + {name}" : name;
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
    private readonly DispatcherTimer _releaseCheck = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(10) };
    private int _heldKey;
    private Action? _onRelease;
    private int _nextId = 1;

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

    /// <summary>Returns an id for <see cref="Remove"/>, or null if another app already owns the key.</summary>
    public int? Add(KeyChoice key, Action pressed)
    {
        int id = _nextId++;
        uint modifiers = Native.MOD_NOREPEAT | (key.Ctrl ? Native.MOD_CONTROL : 0);
        if (!Native.RegisterHotKey(_receiver.Handle, id, modifiers, key.VirtualKey)) return null;
        _actions[id] = pressed;
        return id;
    }

    /// <summary>
    /// Adds a key that also reports its release. RegisterHotKey only reports the press, so the key is
    /// checked every few milliseconds until it is up. If an app running as administrator is in front,
    /// Windows hides the key and the release comes at once, so a hold acts as a tap.
    /// </summary>
    public int? AddHold(KeyChoice key, Action pressed, Action released) => Add(key, () =>
    {
        _heldKey = (int)key.VirtualKey;
        _onRelease = released;
        pressed();
        _releaseCheck.Start();
    });

    public void Remove(int id)
    {
        Native.UnregisterHotKey(_receiver.Handle, id);
        _actions.Remove(id);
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
        foreach (int id in _actions.Keys.ToArray()) Remove(id);
        _receiver.Dispose();
    }
}
