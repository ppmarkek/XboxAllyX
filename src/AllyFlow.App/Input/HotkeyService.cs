using AllyFlow.App.Native;

namespace AllyFlow.App.Input;

/// <summary>System-wide keyboard hotkey for the quick disable, via RegisterHotKey on our own window.</summary>
public sealed class HotkeyService : IDisposable
{
    private const int HotkeyId = 0xA11F;
    private static readonly UIntPtr SubclassId = new(0xA11F);

    private readonly IntPtr _hwnd;
    private readonly Win32.SubclassProc _proc; // kept alive for the native callback
    private bool _subclassed;
    private bool _registered;

    public HotkeyService(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _proc = WndProc;
        _subclassed = Win32.SetWindowSubclass(_hwnd, _proc, SubclassId, UIntPtr.Zero);
    }

    public event Action? Pressed;

    public static readonly string[] Keys = { "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12" };

    /// <summary>Returns false if the combination is already taken by another application.</summary>
    public bool Register(bool ctrl, bool alt, bool shift, bool win, string key)
    {
        Unregister();
        if (!_subclassed) return false;
        int idx = Array.IndexOf(Keys, key);
        if (idx < 0) return false;
        uint vk = (uint)(0x74 + idx); // VK_F5 = 0x74

        uint mods = Win32.MOD_NOREPEAT;
        if (ctrl) mods |= Win32.MOD_CONTROL;
        if (alt) mods |= Win32.MOD_ALT;
        if (shift) mods |= Win32.MOD_SHIFT;
        if (win) mods |= Win32.MOD_WIN;

        _registered = Win32.RegisterHotKey(_hwnd, HotkeyId, mods, vk);
        return _registered;
    }

    public void Unregister()
    {
        if (_registered) Win32.UnregisterHotKey(_hwnd, HotkeyId);
        _registered = false;
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData)
    {
        if (msg == Win32.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            Pressed?.Invoke();
            return IntPtr.Zero;
        }
        return Win32.DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        Unregister();
        if (_subclassed) Win32.RemoveWindowSubclass(_hwnd, _proc, SubclassId);
        _subclassed = false;
    }
}
