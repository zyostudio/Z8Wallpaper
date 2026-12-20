using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Z8Wall.Models;

public enum PerformancePreset
{
    Automatic = 0,
    BatterySaver = 1,
    Balanced = 2,
    HighQuality = 3
}

public enum DesktopHostState
{
    Idle = 0,
    Live = 1,
    Paused = 2,
    Error = 3
}

/// <summary>All persistent user preferences. Serialized to LocalAppData as JSON.</summary>
public sealed class AppSettings : INotifyPropertyChanged
{
    private string _selectedWallpaperId = string.Empty;
    private string _lastAppliedWallpaperId = string.Empty;
    private double _volume = 0.65;
    private bool _isMuted;
    private bool _loop = true;
    private PerformancePreset _performancePreset = PerformancePreset.Automatic;
    private bool _pauseOnFullscreenApps = true;
    private bool _pauseOnGames = true;
    private bool _pauseOnMaximizedWindows;
    private bool _pauseOnBattery;
    private bool _startWithWindows = true;
    private bool _startMinimized = true;
    private bool _autoRestoreLastWallpaper = true;
    private bool _retryRestoreOnFailure = true;
    private string _selectedCategory = CategoryCatalog.All;
    private List<string> _favorites = new();
    private string _monitorPreference = "All";
    private bool _showSystemMonitor = true;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int SchemaVersion { get; set; } = 3;

    /// <summary>Wallpaper currently loaded into the preview (remembered across launches).</summary>
    public string SelectedWallpaperId
    {
        get => _selectedWallpaperId;
        set => Set(ref _selectedWallpaperId, value ?? string.Empty);
    }

    /// <summary>Last wallpaper successfully sent to the real desktop host.</summary>
    public string LastAppliedWallpaperId
    {
        get => _lastAppliedWallpaperId;
        set => Set(ref _lastAppliedWallpaperId, value ?? string.Empty);
    }

    public double Volume
    {
        get => _volume;
        set => Set(ref _volume, value);
    }

    public bool IsMuted
    {
        get => _isMuted;
        set => Set(ref _isMuted, value);
    }

    public bool Loop
    {
        get => _loop;
        set => Set(ref _loop, value);
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PerformancePreset PerformancePreset
    {
        get => _performancePreset;
        set => Set(ref _performancePreset, value);
    }

    // Background behavior (defaults pause for fullscreen apps and detected games).
    public bool PauseOnFullscreenApps
    {
        get => _pauseOnFullscreenApps;
        set => Set(ref _pauseOnFullscreenApps, value);
    }

    public bool PauseOnGames
    {
        get => _pauseOnGames;
        set => Set(ref _pauseOnGames, value);
    }

    public bool PauseOnMaximizedWindows
    {
        get => _pauseOnMaximizedWindows;
        set => Set(ref _pauseOnMaximizedWindows, value);
    }

    public bool PauseOnBattery
    {
        get => _pauseOnBattery;
        set => Set(ref _pauseOnBattery, value);
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set => Set(ref _startWithWindows, value);
    }

    /// <summary>When Windows launches Z8Wall at sign-in, stay in the tray instead of opening the window.</summary>
    public bool StartMinimized
    {
        get => _startMinimized;
        set => Set(ref _startMinimized, value);
    }

    public bool AutoRestoreLastWallpaper
    {
        get => _autoRestoreLastWallpaper;
        set => Set(ref _autoRestoreLastWallpaper, value);
    }

    /// <summary>Keep retrying the last wallpaper restore while Explorer finishes starting after sign-in.</summary>
    public bool RetryRestoreOnFailure
    {
        get => _retryRestoreOnFailure;
        set => Set(ref _retryRestoreOnFailure, value);
    }

    /// <summary>Last category filter in the Wallpaper Library (All, Anime, ..., Imported).</summary>
    public string SelectedCategory
    {
        get => _selectedCategory;
        set => Set(ref _selectedCategory, value ?? CategoryCatalog.All);
    }

    public List<string> Favorites
    {
        get => _favorites;
        set => _favorites = value ?? new List<string>();
    }

    /// <summary>"All" or a monitor device name such as \\.\DISPLAY1.</summary>
    public string MonitorPreference
    {
        get => _monitorPreference;
        set => Set(ref _monitorPreference, value ?? "All");
    }

    public bool ShowSystemMonitor
    {
        get => _showSystemMonitor;
        set => Set(ref _showSystemMonitor, value);
    }

    public void Normalize()
    {
        SchemaVersion = 3;

        if (double.IsNaN(Volume) || double.IsInfinity(Volume)) Volume = 0.65;
        Volume = Math.Clamp(Volume, 0.0, 1.0);

        if (!Enum.IsDefined(PerformancePreset)) PerformancePreset = PerformancePreset.Automatic;

        _selectedWallpaperId ??= string.Empty;
        _lastAppliedWallpaperId ??= string.Empty;

        if (!CategoryCatalog.FilterNames.Contains(SelectedCategory, StringComparer.OrdinalIgnoreCase))
        {
            _selectedCategory = CategoryCatalog.All;
        }
        else
        {
            _selectedCategory = CategoryCatalog.FilterNames.First(
                c => string.Equals(c, SelectedCategory, StringComparison.OrdinalIgnoreCase));
        }

        _monitorPreference = string.IsNullOrWhiteSpace(_monitorPreference) ? "All" : _monitorPreference.Trim();

        Favorites ??= new List<string>();
        _favorites = Favorites
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void RaiseFavoritesChanged() => OnPropertyChanged(nameof(Favorites));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
