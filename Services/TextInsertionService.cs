using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;

namespace MicType.Services;

public sealed record TextDeliveryResult(bool Inserted, bool CopiedToClipboard, bool PasteVerified);

public sealed class TextInsertionService
{
    public TargetContext CaptureTarget()
    {
        var window = NativeMethods.GetForegroundWindow();
        var editable = false;
        AutomationElement? element = null;
        try
        {
            element = AutomationElement.FocusedElement;
            editable = element is not null && IsEditable(element);
        }
        catch { }

        var name = "Unknown app";
        try
        {
            NativeMethods.GetWindowThreadProcessId(window, out var pid);
            name = Process.GetProcessById((int)pid).ProcessName;
        }
        catch { }
        return new TargetContext(window, editable, name, element);
    }

    public async Task<TextDeliveryResult> DeliverAsync(TargetContext target, string text)
    {
        IDataObject? previous = null;
        try { previous = Clipboard.GetDataObject(); } catch { }

        if (!await TrySetClipboardAsync(text))
            return new TextDeliveryResult(false, false, false);

        // No confidently editable target: the text is already safely copied and
        // can be pasted by the user without another click.
        if (!target.IsEditable || target.WindowHandle == IntPtr.Zero)
            return new TextDeliveryResult(false, true, false);

        try
        {
            if (NativeMethods.GetForegroundWindow() != target.WindowHandle)
            {
                NativeMethods.SetForegroundWindow(target.WindowHandle);
                await Task.Delay(100);
            }

            try { target.FocusedElement?.SetFocus(); }
            catch { }
            await Task.Delay(40);

            // Focus may have changed while restoring the captured UIA element.
            // Never synthesize Ctrl+V into a different foreground application.
            if (NativeMethods.GetForegroundWindow() != target.WindowHandle)
                return new TextDeliveryResult(false, true, false);

            var before = TryReadValue(target.FocusedElement);
            var inputs = new[]
            {
                Key(0x11, false), Key(0x56, false), Key(0x56, true), Key(0x11, true)
            };
            var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.Input>());
            if (sent != inputs.Length)
                return new TextDeliveryResult(false, true, false);

            await Task.Delay(300);
            var verified = HasValueChanged(target.FocusedElement, before);
            if (verified && previous is not null)
                TryRestoreClipboard(previous, text);

            // When UI Automation cannot prove that the editor changed (common
            // with Chromium, Electron, terminals, and custom editors), leave the
            // dictated text in the clipboard as a guaranteed fallback.
            return new TextDeliveryResult(true, !verified, verified);
        }
        catch
        {
            // Clipboard already contains the text, even if focus restoration or
            // key synthesis failed.
            return new TextDeliveryResult(false, true, false);
        }
    }

    public Task<bool> CopyAsync(string text) => TrySetClipboardAsync(text);

    public void Copy(string text)
    {
        _ = TrySetClipboardAsync(text);
    }

    // Another app briefly holding the clipboard open is common; retry instead of failing.
    private static async Task<bool> TrySetClipboardAsync(string text)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, true);
                return true;
            }
            catch { await Task.Delay(50 + attempt * 20); }
        }
        return false;
    }

    private static bool IsEditable(AutomationElement element)
    {
        var current = element.Current;
        if (!current.IsEnabled || !current.IsKeyboardFocusable) return false;

        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var valuePattern))
            return !((ValuePattern)valuePattern).Current.IsReadOnly;

        var type = current.ControlType;
        if (type == ControlType.Edit) return true;

        // Document/Custom + a text pattern covers contenteditable pages,
        // Electron editors (including VS Code), terminals, and similar controls.
        var hasTextPattern = element.TryGetCurrentPattern(TextPattern.Pattern, out _);
        return hasTextPattern && (type == ControlType.Document || type == ControlType.Custom);
    }

    private static string? TryReadValue(AutomationElement? element)
    {
        if (element is null) return null;
        try
        {
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var valuePattern))
                return "value:" + ((ValuePattern)valuePattern).Current.Value;
            if (element.TryGetCurrentPattern(TextPattern.Pattern, out var textPattern))
                return "text:" + ((TextPattern)textPattern).DocumentRange.GetText(65536);
        }
        catch { }
        return null;
    }

    private static bool HasValueChanged(AutomationElement? element, string? before)
    {
        if (before is null) return false;
        var after = TryReadValue(element);
        return after is not null && !string.Equals(before, after, StringComparison.Ordinal);
    }

    private static void TryRestoreClipboard(IDataObject previous, string insertedText)
    {
        try
        {
            // Do not overwrite something the user copied during the paste delay.
            if (!Clipboard.ContainsText() ||
                !string.Equals(Clipboard.GetText(), insertedText, StringComparison.Ordinal))
                return;
            Clipboard.SetDataObject(previous, true);
        }
        catch { }
    }

    private static NativeMethods.Input Key(ushort vk, bool up) => new()
    {
        type = NativeMethods.InputKeyboard,
        data = new NativeMethods.InputUnion { keyboard = new NativeMethods.KeyboardInput { vk = vk, flags = up ? NativeMethods.KeyUp : 0 } }
    };
}
