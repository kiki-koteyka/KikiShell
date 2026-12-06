using System.Runtime.InteropServices;

namespace KikiShell.App.Interop;

/// <summary>
/// Low-level keyboard hook. Fires only for the virtual keys the caller filters on;
/// the callback returns fast and never swallows events (everything passes through).
/// </summary>
internal sealed class KeyHook : IDisposable
{
    // Virtual keys this app reacts to.
    public const int VkCapsLock = 0x14;
    public const int VkNumLock = 0x90;
    public const int VkScrollLock = 0x91;
    public const int VkMediaPlayPause = 0xB3;
    public const int VkMediaNext = 0xB0;
    public const int VkMediaPrev = 0xB1;
    public const int VkMediaStop = 0xB2;
    public const int VkVolumeMute = 0xAD;
    public const int VkVolumeDown = 0xAE;
    public const int VkVolumeUp = 0xAF;

    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x100;
    private const int WmSysKeyDown = 0x104;

    public event Action<int>? KeyPressed;

    private IntPtr _hook;
    private readonly HookProc _proc;

    public KeyHook() => _proc = Callback;

    /// <returns>true, если хук установлен (или уже был установлен).</returns>
    public bool Start()
    {
        if (_hook != IntPtr.Zero) return true;
        _hook = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) return false; // повторный Start может повторить попытку
        return true;
    }

    public bool IsInstalled => _hook != IntPtr.Zero;

    public void Dispose()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (wParam == WmKeyDown || wParam == WmSysKeyDown))
        {
            // KBDLLHOOKSTRUCT.vkCode is the first field of the struct.
            var vk = Marshal.ReadInt32(lParam);
            switch (vk)
            {
                case VkCapsLock or VkNumLock or VkScrollLock or VkMediaPlayPause
                     or VkMediaNext or VkMediaPrev or VkMediaStop
                     or VkVolumeMute or VkVolumeDown or VkVolumeUp:
                    KeyPressed?.Invoke(vk);
                    break;
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetModuleHandle(string? name);
}
