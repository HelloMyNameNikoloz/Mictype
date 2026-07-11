using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace MicType.Services;

public sealed class KeyboardHook : IDisposable
{
    private readonly NativeMethods.HookProc _callback;
    private IntPtr _hook;
    private Thread? _thread;
    private Dispatcher? _dispatcher;
    private bool _leftWin;
    private bool _rightWin;
    private bool _swallowHUp;

    public bool Enabled { get; set; } = true;
    public bool CaptureEscape { get; set; }
    public event Action? WinHPressed;
    public event Action? EscapePressed;

    public KeyboardHook() => _callback = HookCallback;

    // The hook runs on its own thread with a private message loop. If it lived on the UI
    // thread, any stall there would delay every keystroke system-wide until Windows
    // silently drops the hook — after which Win+H stops working for good.
    public void Install()
    {
        if (_thread is not null) return;
        Exception? failure = null;
        using var ready = new ManualResetEventSlim(false);
        _thread = new Thread(() =>
        {
            try
            {
                _hook = NativeMethods.SetWindowsHookEx(NativeMethods.WhKeyboardLl, _callback, NativeMethods.GetModuleHandle(null), 0);
                if (_hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to intercept Win+H.");
                _dispatcher = Dispatcher.CurrentDispatcher;
            }
            catch (Exception ex) { failure = ex; return; }
            finally { ready.Set(); }
            Dispatcher.Run();
            if (_hook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }) { IsBackground = true, Name = "MicType.KeyboardHook" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
        if (failure is not null) { _thread = null; throw failure; }
    }

    private IntPtr HookCallback(int code, IntPtr message, IntPtr data)
    {
        if (code < 0) return NativeMethods.CallNextHookEx(_hook, code, message, data);
        var info = Marshal.PtrToStructure<NativeMethods.KbdLlHookStruct>(data);
        var down = message == (IntPtr)NativeMethods.WmKeyDown || message == (IntPtr)NativeMethods.WmSysKeyDown;
        var up = message == (IntPtr)NativeMethods.WmKeyUp || message == (IntPtr)NativeMethods.WmSysKeyUp;

        if (info.vkCode == NativeMethods.VkLwin) _leftWin = down || (!up && _leftWin);
        if (info.vkCode == NativeMethods.VkRwin) _rightWin = down || (!up && _rightWin);
        var winHeld = _leftWin || _rightWin;

        if (info.vkCode == NativeMethods.VkH)
        {
            if (down && winHeld)
            {
                if (Enabled)
                {
                    if (!_swallowHUp)
                    {
                        _swallowHUp = true;
                        // The shell treats a Win press with no other key press reaching it as
                        // "open Start"; a masking key press while Win is still down prevents that.
                        SendDummyKey();
                        WinHPressed?.Invoke();
                    }
                    return (IntPtr)1;
                }
            }
            else if (down)
            {
                // Plain H press: any leftover swallow state is stale (e.g. a missed key-up
                // while an elevated window had focus) — clear it so we never eat a real H.
                _swallowHUp = false;
            }
            else if (up && _swallowHUp)
            {
                _swallowHUp = false;
                return (IntPtr)1;
            }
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
        _dispatcher?.InvokeShutdown();
        _dispatcher = null;
        _thread = null;
    }
}
