using System.IO;
using Z8Wall.Models;

namespace Z8Wall.Services;

public sealed record ImportResult(string SourcePath, string? ImportedPath, string? Error)
{
    public bool Success => ImportedPath is not null;
}

/// <summary>
/// Owns the wallpaper folders (seed, scan, metadata, import, delete) and watches them for changes.
/// </summary>
public sealed class WallpaperLibraryService : IDisposable
{
    private static readonly string[] SupportedExtensions = { ".mp4" };

    private readonly SettingsService _settings;
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private long _suppressWatcherUntilTick;
    private bool _disposed;

    public event Action? LibraryChangedExternally;

    public WallpaperLibraryService(SettingsService settings)
    {
        _settings = settings;
    }

    public static bool IsSupportedFile(string path) =>
        SupportedExtensions.Any(ext => string.Equals(Path.GetExtension(path), ext, StringComparison.OrdinalIgnoreCase));

    /// <summary>Copies bundled wallpapers into the user's local library when missing.</summary>
    public void EnsureSeeded()
    {
        try
        {
            AppPaths.EnsureCreated();
            var seedRoot = AppPaths.SeedWallpapersRoot;
            if (!Directory.Exists(seedRoot)) return;

            SuppressWatcher(4000);
            var copied = 0;
            foreach (var category in CategoryCatalog.AllFolderNames)
            {
                if (category == CategoryCatalog.Imported) continue;
                var sourceDir = Path.Combine(seedRoot, category);
                if (!Directory.Exists(sourceDir)) continue;
                var destDir = Path.Combine(AppPaths.WallpapersRoot, category);
                Directory.CreateDirectory(destDir);
                foreach (var source in Directory.EnumerateFiles(sourceDir, "*.mp4"))
                {
                    var dest = Path.Combine(destDir, Path.GetFileName(source));
                    if (File.Exists(dest)) continue;
                    try
                    {
                        File.Copy(source, dest, overwrite: false);
                        copied++;
                    }
                    catch (IOException)
                    {
                        // Another instance may have copied it concurrently; verify it exists.
                        if (!File.Exists(dest)) throw;
                    }
                }
            }

            if (copied > 0) AppLog.Info($"Seeded {copied} bundled wallpaper(s) into {AppPaths.WallpapersRoot}.");
        }
        catch (Exception ex)
        {
            // Seeding is best effort; the library still works with whatever is already present.
            AppLog.Error("Seeding bundled wallpapers failed.", ex);
        }
    }

    /// <summary>Scans all wallpaper folders and reads metadata. Blocking STA work.</summary>
    public IReadOnlyList<WallpaperItem> Scan()
    {
        AppPaths.EnsureCreated();
        EnsureSeeded();

        var favorites = new HashSet<string>(_settings.Settings.Favorites, StringComparer.OrdinalIgnoreCase);
        var items = new List<WallpaperItem>();

        try
        {
            foreach (var file in Directory.EnumerateFiles(AppPaths.WallpapersRoot, "*", SearchOption.AllDirectories))
            {
                if (!IsSupportedFile(file)) continue;
                try
                {
                    var item = BuildItem(file, favorites);
                    if (item is not null) items.Add(item);
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Skipping unreadable wallpaper '{file}': {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Wallpaper folder scan failed.", ex);
        }

        return items
            .OrderBy(i => CategoryCatalog.OrderOf(i.Category))
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task<IReadOnlyList<WallpaperItem>> ScanAsync() => StaRunner.RunAsync(Scan);

    /// <summary>Explains why the scan found nothing, for the empty state.</summary>
    public static string LibraryFolderHint => AppPaths.WallpapersRoot;

    private WallpaperItem? BuildItem(string filePath, HashSet<string> favorites)
    {
        var fi = new FileInfo(filePath);
        if (!fi.Exists) return null;

        var relative = Path.GetRelativePath(AppPaths.WallpapersRoot, filePath).Replace('\\', '/');
        if (relative.StartsWith("..", StringComparison.Ordinal)) return null;

        var segments = relative.Split('/');
        var folder = segments.Length > 1 ? segments[0] : string.Empty;
        var category = CategoryCatalog.AllFolderNames.FirstOrDefault(
            c => string.Equals(c, folder, StringComparison.OrdinalIgnoreCase)) ?? CategoryCatalog.Imported;

        ShellInterop.TryGetMediaProperties(filePath, out var props);
        var description = category == CategoryCatalog.Imported
            ? "Imported from your PC. Stored locally in your Z8Wall library."
            : $"A {CategoryCatalog.DisplayNameFor(category)} live wallpaper from your Z8Wall collection.";

        return new WallpaperItem
        {
            Id = relative,
            RelativePath = relative,
            FilePath = fi.FullName,
            Name = Path.GetFileNameWithoutExtension(fi.Name),
            Category = category,
            Description = description,
            Width = props.Width,
            Height = props.Height,
            DurationSeconds = props.DurationSeconds,
            FileSizeBytes = fi.Length,
            AddedUtc = fi.CreationTimeUtc,
            FileModifiedUtc = fi.LastWriteTimeUtc,
            IsFavorite = favorites.Contains(relative)
        };
    }

    /// <summary>Copies user-selected videos into Wallpapers/Imported. Blocking; run off the UI thread.</summary>
    public IReadOnlyList<ImportResult> ImportFiles(IEnumerable<string> sourceFiles)
    {
        var results = new List<ImportResult>();
        var importedDir = Path.Combine(AppPaths.WallpapersRoot, CategoryCatalog.Imported);
        try
        {
            Directory.CreateDirectory(importedDir);
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not create Imported folder.", ex);
            foreach (var src in sourceFiles) results.Add(new ImportResult(src, null, "Could not create the Imported folder."));
            return results;
        }

        SuppressWatcher(4000);
        foreach (var raw in sourceFiles)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw))
                {
                    results.Add(new ImportResult(raw, null, "File not found."));
                    continue;
                }

                if (!IsSupportedFile(raw))
                {
                    results.Add(new ImportResult(raw, null, "Only MP4 videos are supported. Convert this file to H.264 MP4 first."));
                    continue;
                }

                var sourceInfo = new FileInfo(raw);
                if (sourceInfo.Length <= 0)
                {
                    results.Add(new ImportResult(raw, null, "The file is empty."));
                    continue;
                }

                var baseName = SanitizeFileName(Path.GetFileNameWithoutExtension(raw));
                var dest = GetUniqueDestination(importedDir, baseName);
                File.Copy(raw, dest, overwrite: false);
                results.Add(new ImportResult(raw, dest, null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                AppLog.Error($"Import failed for '{raw}'.", ex);
                results.Add(new ImportResult(raw, null, ex is UnauthorizedAccessException
                    ? "Access denied while copying the file."
                    : "Could not copy the file: " + ex.Message));
            }
        }
        return results;
    }

    public Task<IReadOnlyList<ImportResult>> ImportFilesAsync(IEnumerable<string> sourceFiles)
    {
        var list = sourceFiles.ToList();
        return Task.Run(() => ImportFiles(list));
    }

    /// <summary>Deletes a user-imported wallpaper and its thumbnail cache. Never deletes bundled wallpapers.</summary>
    public (bool Ok, string? Error) Delete(WallpaperItem item)
    {
        if (!item.IsImported)
            return (false, "Bundled wallpapers cannot be deleted. You can remove it from favorites instead.");

        try
        {
            var full = Path.GetFullPath(item.FilePath);
            var importedRoot = Path.GetFullPath(Path.Combine(AppPaths.WallpapersRoot, CategoryCatalog.Imported)) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(importedRoot, StringComparison.OrdinalIgnoreCase))
                return (false, "Only imported wallpapers can be deleted.");

            SuppressWatcher(3000);
            if (File.Exists(full)) File.Delete(full);
            ThumbnailService.Invalidate(item);
            return (true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error($"Delete failed for '{item.Id}'.", ex);
            return (false, "Could not delete the wallpaper: " + ex.Message);
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? ' ' : c).ToArray()).Trim();
        while (cleaned.Contains("  ", StringComparison.Ordinal)) cleaned = cleaned.Replace("  ", " ", StringComparison.Ordinal);
        if (cleaned.Length > 90) cleaned = cleaned[..90].Trim();
        return cleaned.Length == 0 ? "Imported Wallpaper" : cleaned;
    }

    private static string GetUniqueDestination(string dir, string baseName)
    {
        var candidate = Path.Combine(dir, baseName + ".mp4");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(dir, $"{baseName} ({index}).mp4");
            index++;
        }
        return candidate;
    }

    public void StartWatching()
    {
        if (_disposed || _watcher is not null) return;
        try
        {
            AppPaths.EnsureCreated();
            _watcher = new FileSystemWatcher(AppPaths.WallpapersRoot)
            {
                IncludeSubdirectories = true,
                Filter = "*.mp4",
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                EnableRaisingEvents = true
            };
            _watcher.Created += OnFsEvent;
            _watcher.Deleted += OnFsEvent;
            _watcher.Changed += OnFsEvent;
            _watcher.Renamed += OnFsRenamed;
            _debounceTimer = new Timer(_ => RaiseExternalChange(), null, Timeout.Infinite, Timeout.Infinite);
        }
        catch (Exception ex)
        {
            AppLog.Warn("File watcher unavailable: " + ex.Message);
        }
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e) => ScheduleChange();

    private void OnFsRenamed(object sender, RenamedEventArgs e) => ScheduleChange();

    private void ScheduleChange()
    {
        if (_disposed) return;
        if (Environment.TickCount64 < Interlocked.Read(ref _suppressWatcherUntilTick)) return;
        try
        {
            _debounceTimer?.Change(1800, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void RaiseExternalChange()
    {
        if (_disposed) return;
        if (Environment.TickCount64 < Interlocked.Read(ref _suppressWatcherUntilTick)) return;
        try
        {
            LibraryChangedExternally?.Invoke();
        }
        catch (Exception ex)
        {
            AppLog.Error("Library change handler failed.", ex);
        }
    }

    private void SuppressWatcher(int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        Interlocked.Exchange(ref _suppressWatcherUntilTick, until);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_watcher is not null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Created -= OnFsEvent;
                _watcher.Deleted -= OnFsEvent;
                _watcher.Changed -= OnFsEvent;
                _watcher.Renamed -= OnFsRenamed;
                _watcher.Dispose();
                _watcher = null;
            }
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Library watcher shutdown issue: " + ex.Message);
        }
    }
}
