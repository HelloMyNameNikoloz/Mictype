using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MicType.Services;

public sealed class KeyboardHook : IDisposable
{
    private readonly NativeMethods.HookProc _callback;
    private IntPtr _hook;
    private bool _leftWin;
    private bool _rightWin;
    private bool _swallowHUp;

    public bool Enabled { get; set; } = true;
    public bool CaptureEscape { get; set; }
    public event Action? WinHPressed;
    public event Action? EscapePressed;

    public KeyboardHook() => _callback = HookCallback;

    public void Install()
    {
        if (_hook != IntPtr.Zero) return;
        _hook = NativeMethods.SetWindowsHookEx(NativeMethods.WhKeyboardLl, _callback, NativeMethods.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to intercept Win+H.");
    }

    private IntPtr HookCallback(int code, IntPtr message, IntPtr data)
    {
        if (code < 0) return NativeMethods.CallNextHookEx(_hook, code, message, data);
        var info = Marshal.PtrToStructure<NativeMethods.KbdLlHookStruct>(data);
        var down = message == (IntPtr)NativeMethods.WmKeyDown || message == (IntPtr)NativeMethods.WmSysKeyDown;
        var up = message == (IntPtr)NativeMethods.WmKeyUp || message == (IntPtr)NativeMethods.WmSysKeyUp;

        if (info.vkCode == NativeMethods.VkLwin) _leftWin = down || (!up && _leftWin);
        if (info.vkCode == NativeMethods.VkRwin) _rightWin = down || (!up && _rightWin);

        if (Enabled && info.vkCode == NativeMethods.VkH && down && (_leftWin || _rightWin))
        {
            if (!_swallowHUp)
            {
                _swallowHUp = true;
                // The shell treats a Win press with no other key reaching it as "open Start".
                // Injecting a no-op key while Win is still down prevents the swallowed H
                // from leaving Windows with what looks like a bare Win press-release.
                SendDummyKey();
                WinHPressed?.Invoke();
            }
            return (IntPtr)1;
        }

        if (Enabled && info.vkCode == NativeMethods.VkH && up && _swallowHUp)
        {
            _swallowHUp = false;
            return (IntPtr)1;
        }

        if (Enabled && CaptureEscape && info.vkCode == NativeMethods.VkEscape)
        {
            if (down) EscapePressed?.Invoke();
            return (IntPtr)1;
        }

        return NativeMethods.CallNextHookEx(_hook, code, message, data);
    }

    private static void SendDummyKey()
    {
        // Down + up: the shell only skips the Start menu when a key was pressed
        // (not merely released) between Win going down and Win going up.
        var inputs = new[]
        {
            new NativeMethods.Input
            {
                type = NativeMethods.InputKeyboard,
                data = new NativeMethods.InputUnion { keyboard = new NativeMethods.KeyboardInput { vk = NativeMethods.VkNone } }
            },
            new NativeMethods.Input
            {
                type = NativeMethods.InputKeyboard,
                data = new NativeMethods.InputUnion { keyboard = new NativeMethods.KeyboardInput { vk = NativeMethods.VkNone, flags = NativeMethods.KeyUp } }
            }
        };
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.Input>());
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }
}
