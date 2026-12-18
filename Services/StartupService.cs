using Microsoft.Win32;

namespace Z8Wall.Services;

/// <summary>Manages the per-user Windows Run entry for "Start with Windows".</summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Z8Wall";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not read startup registry entry.", ex);
            return false;
        }
    }

    public static bool PointsToCurrentExecutable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            if (key?.GetValue(ValueName) is not string value || string.IsNullOrWhiteSpace(value)) return false;
            var expected = "\"" + AppPaths.ExecutablePath + "\"";
            return string.Equals(value.Trim(), expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not verify startup registry entry.", ex);
            return false;
        }
    }

    public static bool SetEnabled(bool enabled, out string? error)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled)
            {
                var command = "\"" + AppPaths.ExecutablePath + "\"";
                key.SetValue(ValueName, command, RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppLog.Error($"Could not {(enabled ? "enable" : "disable")} startup entry.", ex);
            return false;
        }
    }
}
