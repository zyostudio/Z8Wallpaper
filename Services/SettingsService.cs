using System.IO;
using System.Text;
using System.Text.Json;
using Z8Wall.Models;

namespace Z8Wall.Services;

/// <summary>Loads and atomically saves user settings, recovering safely from corrupt JSON.</summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly UTF8Encoding Utf8 = new(false);

    public AppSettings Settings { get; private set; } = new();
    public string? LoadWarning { get; private set; }

    public void Load()
    {
        LoadWarning = null;
        try
        {
            Directory.CreateDirectory(AppPaths.DataRoot);
            if (!File.Exists(AppPaths.SettingsFile))
            {
                Settings = new AppSettings();
                return;
            }

            var json = File.ReadAllText(AppPaths.SettingsFile, Encoding.UTF8);
            AppSettings? loaded;
            try
            {
                loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            {
                BackupCorruptSettings();
                Settings = new AppSettings();
                LoadWarning = "Your Z8Wall settings file could not be read. A backup was kept and defaults were restored.";
                AppLog.Error("Settings file was corrupt; defaults restored.", ex);
                return;
            }

            Settings = loaded ?? new AppSettings();
            var previousSchema = Settings.SchemaVersion;
            Settings.Normalize();

            // Schema 2: Z8Wall starts with Windows by default so the live wallpaper is restored at sign-in.
            if (previousSchema < 2)
            {
                Settings.StartWithWindows = true;
                AppLog.Info("Upgraded settings: Start with Windows is now enabled by default.");
            }

            // Schema 3 adds tray-only startup at sign-in and restore retries.
            if (previousSchema < 3)
            {
                Settings.StartMinimized = true;
                Settings.RetryRestoreOnFailure = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Settings = new AppSettings();
            LoadWarning = "Z8Wall could not read its settings file. Defaults are being used for this session.";
            AppLog.Error("Could not read settings file.", ex);
        }
    }

    public void Save()
    {
        try
        {
            Settings.Normalize();
            Directory.CreateDirectory(AppPaths.DataRoot);
            var json = JsonSerializer.Serialize(Settings, JsonOptions);
            var tempPath = AppPaths.SettingsFile + ".tmp";
            File.WriteAllText(tempPath, json, Utf8);
            File.Move(tempPath, AppPaths.SettingsFile, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not save settings.", ex);
        }
    }

    public void ResetToDefaults()
    {
        Settings = new AppSettings();
        Settings.Normalize();
        Save();
    }

    private static void BackupCorruptSettings()
    {
        try
        {
            if (!File.Exists(AppPaths.SettingsFile)) return;
            var backup = Path.Combine(
                AppPaths.DataRoot,
                $"settings.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(AppPaths.SettingsFile, backup, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not back up corrupt settings file.", ex);
        }
    }
}
