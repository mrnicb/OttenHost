using Microsoft.Win32;

namespace OttenHost.Services;

/// <summary>
/// Registers or removes OttenHost from the current user's Windows startup Run key.
/// </summary>
public sealed class WindowsAutostartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "OttenHost";

    public bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var existing = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(existing);
        }
        catch
        {
            return false;
        }
    }

    public void Apply(bool enabled, bool startMinimized, bool isPortable)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

        if (key is null)
            return;

        if (!enabled)
        {
            if (key.GetValue(ValueName) is not null)
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
            return;

        var args = new List<string> { $"\"{exePath}\"" };
        if (startMinimized)
            args.Add("--minimized");
        if (isPortable)
            args.Add("--portable");

        key.SetValue(ValueName, string.Join(' ', args), RegistryValueKind.String);
    }
}
