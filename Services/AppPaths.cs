using System.IO;
using System.Text;
using Z8Wall.Models;

namespace Z8Wall.Services;

/// <summary>
/// Central location for Z8Wall user data. Settings, the wallpaper library and
/// caches live under LocalAppData so installed builds never write into Program Files.
/// </summary>
public static class AppPaths
{
    public const string AppName = "Z8Wall";
    public const string StudioName = "Zyo Studio";
    public const string Version = "1.0.0";
    public const string Tagline = "Your Desktop. Your Motion. Your Style.";

    public static string DataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        StudioName, AppName);

    public static string WallpapersRoot => Path.Combine(DataRoot, "Wallpapers");
    public static string ThumbnailCacheRoot => Path.Combine(DataRoot, "Thumbnails");
    public static string LogsRoot => Path.Combine(DataRoot, "Logs");
    public static string SettingsFile => Path.Combine(DataRoot, "settings.json");
    public static string SeedWallpapersRoot => Path.Combine(AppContext.BaseDirectory, "Wallpapers");
    public static string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Z8Wall.exe");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(ThumbnailCacheRoot);
        Directory.CreateDirectory(LogsRoot);
        Directory.CreateDirectory(WallpapersRoot);
        foreach (var category in CategoryCatalog.AllFolderNames)
        {
            Directory.CreateDirectory(Path.Combine(WallpapersRoot, category));
        }
    }
}

/// <summary>Small rotating log file used for diagnostics and graceful failure investigation.</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static readonly UTF8Encoding Utf8 = new(false);

    public static string LogFile => Path.Combine(AppPaths.LogsRoot, "z8wall.log");

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message) => Write("WARN", message, null);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogsRoot);
                var file = new FileInfo(LogFile);
                if (file.Exists && file.Length > 1024 * 1024)
                {
                    var old = LogFile + ".old";
                    File.Copy(LogFile, old, overwrite: true);
                    File.WriteAllText(LogFile, string.Empty, Utf8);
                }

                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
                if (ex is not null)
                {
                    line += Environment.NewLine + ex;
                }
                File.AppendAllText(LogFile, line + Environment.NewLine, Utf8);
            }
        }
        catch
        {
            // Logging can never be allowed to break the application.
        }
    }
}
