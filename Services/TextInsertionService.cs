using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;

namespace MicType.Services;

public sealed class TextInsertionService
{
    public TargetContext CaptureTarget()
    {
        var window = NativeMethods.GetForegroundWindow();
        var editable = false;
        try
        {
            var element = AutomationElement.FocusedElement;
            if (element is not null)
            {
                if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var valuePattern))
                    editable = !((ValuePattern)valuePattern).Current.IsReadOnly;
                else
                {
                    var type = element.Current.ControlType;
                    editable = element.Current.IsKeyboardFocusable && (type == ControlType.Edit || type == ControlType.Document);
                }
            }
        }
        catch { }

        var name = "Unknown app";
        try
        {
            NativeMethods.GetWindowThreadProcessId(window, out var pid);
            name = Process.GetProcessById((int)pid).ProcessName;
        }
        catch { }
        return new TargetContext(window, editable, name);
    }

    public async Task<bool> InsertAsync(TargetContext target, string text)
    {
        if (!target.IsEditable || target.WindowHandle == IntPtr.Zero) return false;
        IDataObject? previous = null;
        try { previous = Clipboard.GetDataObject(); } catch { }
        try
        {
            if (!await TrySetClipboardAsync(text)) return false;
            NativeMethods.SetForegroundWindow(target.WindowHandle);
            await Task.Delay(120);
            var inputs = new[]
            {
                Key(0x11, false), Key(0x56, false), Key(0x56, true), Key(0x11, true)
            };
            var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.Input>());
            await Task.Delay(450);
            if (previous is not null) { try { Clipboard.SetDataObject(previous, true); } catch { } }
            return sent == inputs.Length;
        }
        catch { return false; }
    }

    public void Copy(string text)
    {
        _ = TrySetClipboardAsync(text);
    }

    // Another app briefly holding the clipboard open is common; retry instead of failing.
    private static async Task<bool> TrySetClipboardAsync(string text)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                Clipboard.SetText(text, TextDataFormat.UnicodeText);
                return true;
            }
            catch { await Task.Delay(70); }
        }
        return false;
    }

    private static NativeMethods.Input Key(ushort vk, bool up) => new()
    {
        type = NativeMethods.InputKeyboard,
        data = new NativeMethods.InputUnion { keyboard = new NativeMethods.KeyboardInput { vk = vk, flags = up ? NativeMethods.KeyUp : 0 } }
    };
}
