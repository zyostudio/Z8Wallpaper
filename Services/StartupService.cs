using Microsoft.Win32;

namespace Z8Wall.Services;

/// <summary>Manages the per-user Windows Run entry for "Start with Windows".</summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Z8Wall";
    public const string StartupArgument = "--startup";

    private static string CommandForCurrentExecutable => "\"" + AppPaths.ExecutablePath + "\" " + StartupArgument;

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
            return string.Equals(value.Trim(), CommandForCurrentExecutable, StringComparison.OrdinalIgnoreCase);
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
                key.SetValue(ValueName, CommandForCurrentExecutable, RegistryValueKind.String);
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
