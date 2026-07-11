using Microsoft.Win32;

namespace MicType.Services;

public static class StartupService
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunPath, true) ?? Registry.CurrentUser.CreateSubKey(RunPath);
        if (enabled)
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Application path is unavailable.");
            key.SetValue("MicType", $"\"{executable}\" --background");
        }
        else key.DeleteValue("MicType", false);
    }

    public static string? GetRegisteredCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunPath, false);
        return key?.GetValue("MicType") as string;
    }
}
