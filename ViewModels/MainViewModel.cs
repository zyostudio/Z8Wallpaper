using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Z8Wall.Models;
using Z8Wall.Services;

namespace Z8Wall.ViewModels;

public enum PageKey
{
    Home,
    Library,
    MyWallpapers,
    Performance,
    Settings,
    About
}

/// <summary>Single application view model: library, preview, desktop host, telemetry and settings.</summary>
public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private const int HistoryLength = 48;

    private readonly Dispatcher _dispatcher;
    private readonly SettingsService _settingsService;
    private readonly WallpaperLibraryService _library;
    private readonly DesktopWallpaperHost _host;
    private readonly SystemMonitorService _monitor;
    private readonly ForegroundActivityService _activityDetector = new();
    private readonly DispatcherTimer _pauseTimer;
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly Dictionary<string, ImageSource> _thumbnailMemory = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<double> _cpuSamples = new();
    private readonly List<double> _ramSamples = new();

    private bool _shutdown;
    private bool _initialized;
    private bool _refreshing;
    private bool _refreshPending;
    private bool _thumbWorkerRunning;
    private bool _thumbWorkerAgain;
    private bool _previewFailed;
    private bool _previewEnded;
    private bool _suppressSettingSideEffects;
    private long _lastScanTick;
    private WallpaperItem? _restoreCandidate;
    private bool _restorePending;
    private bool _restoreStarted;
    private bool _uiActive;

    private WallpaperItem? _currentWallpaper;
    private PageKey _currentPage = PageKey.Home;
    private string _pageTitle = "Home";
    private string _pageSubtitle = "Your desktop, in motion.";

    private string _filterCategory = CategoryCatalog.All;
    private string _searchText = string.Empty;
    private SortChoice _selectedSort;
    private bool _hasVisibleWallpapers;
    private bool _isLibraryBusy;
    private string _emptyStateTitle = "Your library is empty";
    private string _emptyStateText = string.Empty;
    private string _librarySummaryText = string.Empty;
    private bool _hasFavorites;
    private bool _hasImported;
    private string _myWallpapersSummary = string.Empty;

    private bool _isManualPaused;
    private bool _isAutoPaused;
    private string _pauseReason = "None";
    private string _pauseDetail = "No blocking foreground activity detected.";
    private string _previewFailedMessage = string.Empty;

    private PauseDecision _pauseDecision = new(false, "None", "No blocking foreground activity detected.");
    private PowerInfo _power = new(true, false, -1, "AC power");
    private ForegroundActivity _activity = ForegroundActivity.Empty;
    private string _powerText = "AC power";
    private bool _onAcPower = true;
    private DesktopHostStatus _hostStatus = DesktopHostStatus.Idle;

    private double _cpuPercent;
    private double _ramPercent;
    private string _cpuValueText = "--%";
    private string _ramValueText = "-- / -- GB";
    private string _ramPercentText = "--%";
    private string _downloadText = "0 KB/s";
    private string _uploadText = "0 KB/s";
    private string _telemetryUpdatedText = "Waiting for first sample…";
    private IReadOnlyList<double> _cpuHistory = Array.Empty<double>();
    private IReadOnlyList<double> _ramHistory = Array.Empty<double>();

    private ObservableCollection<MonitorChoice> _monitorChoices = new();

    private string _activePresetName = "Automatic";
    private string _activePresetShort = "Adapts to AC power or battery";
    private string _activePresetDescription = string.Empty;
    private string _activePresetGlyph = "\uE945";
    private Brush _activePresetAccent;
    private string _telemetryCadenceText = "Telemetry every 1 s";
    private string _behaviorSummary = "Pause for fullscreen apps, games";
    private bool _lastPolicyOnAc = true;

    private string _toastMessage = string.Empty;
    private bool _toastVisible;
    private bool _toastIsError;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when the Home preview should load a new video.</summary>
    public event Action<WallpaperItem>? PreviewLoadRequested;
    public event Action? PreviewUnloadRequested;
    public event Action? PreviewRestartRequested;

    /// <summary>Raised once the startup restore pass has finished (succeeded or gave up).</summary>
    public event Action? RestoreSettled;

    public MainViewModel()
    {
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        _settingsService = new SettingsService();
        _settingsService.Load();
        Settings = _settingsService.Settings;
        Settings.PropertyChanged += OnSettingChanged;

        _library = new WallpaperLibraryService(_settingsService);
        _library.LibraryChangedExternally += OnLibraryChangedExternally;

        _host = new DesktopWallpaperHost();
        _host.StatusChanged += OnHostStatusChanged;
        _host.MonitorPreferenceCorrected += OnMonitorPreferenceCorrected;
        _hostStatus = _host.Status;

        _monitor = new SystemMonitorService();
        _monitor.MetricsUpdated += OnMetricsUpdated;

        _pauseTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(800)
        };
        _pauseTimer.Tick += (_, _) => RunPauseEvaluation();

        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            _settingsService.Save();
        };

        _toastTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(4.5)
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastVisible = false;
        };

        _selectedSort = SortChoices[0];
        _activePresetAccent = SolidBrush("#45C8FF");

        BuildFilterChips();
        BuildCategoryTiles();
        BuildPresets();
        BuildCommands();

        _filterCategory = Settings.SelectedCategory;
        foreach (var chip in FilterChips) chip.IsSelected = string.Equals(chip.Key, _filterCategory, StringComparison.OrdinalIgnoreCase);
        _behaviorSummary = PerformancePolicy.BehaviorSummary(Settings);
        _activePresetDescription = PerformancePolicy.LongDescription(Settings.PerformancePreset);
        RefreshMonitors();
        _host.SetPlaybackSettings(Settings.Volume, Settings.IsMuted, Settings.Loop);
        _lastPolicyOnAc = _power.OnAc;
    }

    public AppSettings Settings { get; }

    // ---------------------------------------------------------------- commands
    public ICommand NavigateCommand { get; private set; } = null!;
    public ICommand OpenCategoryCommand { get; private set; } = null!;
    public ICommand TogglePlayCommand { get; private set; } = null!;
    public ICommand ToggleMuteCommand { get; private set; } = null!;
    public ICommand ApplyCurrentCommand { get; private set; } = null!;
    public ICommand ChangeWallpaperCommand { get; private set; } = null!;
    public ICommand ImportCommand { get; private set; } = null!;
    public ICommand PreviewWallpaperCommand { get; private set; } = null!;
    public ICommand ApplyWallpaperCommand { get; private set; } = null!;
    public ICommand ToggleFavoriteCommand { get; private set; } = null!;
    public ICommand DeleteWallpaperCommand { get; private set; } = null!;
    public ICommand RefreshLibraryCommand { get; private set; } = null!;
    public ICommand SetFilterCommand { get; private set; } = null!;
    public ICommand ClearFiltersCommand { get; private set; } = null!;
    public ICommand SelectPresetCommand { get; private set; } = null!;
    public ICommand OpenDataFolderCommand { get; private set; } = null!;
    public ICommand OpenLogFileCommand { get; private set; } = null!;
    public ICommand OpenUserGuideCommand { get; private set; } = null!;
    public ICommand ResetSettingsCommand { get; private set; } = null!;

    private void BuildCommands()
    {
        NavigateCommand = new RelayCommand(p => Navigate(p));
        OpenCategoryCommand = new RelayCommand(p =>
        {
            if (p is string key) ApplyCategoryFilter(key);
            Navigate(PageKey.Library);
        });
        TogglePlayCommand = new RelayCommand(TogglePlay);
        ToggleMuteCommand = new RelayCommand(() => Settings.IsMuted = !Settings.IsMuted);
        ApplyCurrentCommand = new RelayCommand(() =>
        {
            if (CurrentWallpaper is null) ShowToast("Choose a wallpaper from your library first.");
            else ApplyToDesktop(CurrentWallpaper);
        });
        ChangeWallpaperCommand = new RelayCommand(() => Navigate(PageKey.Library));
        ImportCommand = new RelayCommand(() => _ = ImportVideosAsync());
        PreviewWallpaperCommand = new RelayCommand(p =>
        {
            if (p is WallpaperItem item)
            {
                SelectWallpaperInternal(item, persist: true);
                Navigate(PageKey.Home);
            }
        });
        ApplyWallpaperCommand = new RelayCommand(p =>
        {
            if (p is WallpaperItem item)
            {
                if (!ReferenceEquals(_currentWallpaper, item) && !string.Equals(_currentWallpaper?.Id, item.Id, StringComparison.OrdinalIgnoreCase))
                {
                    SelectWallpaperInternal(item, persist: true);
                }
                ApplyToDesktop(item);
            }
        });
        ToggleFavoriteCommand = new RelayCommand(p =>
        {
            if (p is WallpaperItem item) ToggleFavorite(item);
        });
        DeleteWallpaperCommand = new RelayCommand(p =>
        {
            if (p is WallpaperItem item) _ = DeleteWallpaperAsync(item);
        });
        RefreshLibraryCommand = new RelayCommand(() => _ = RefreshLibraryAsync(showErrors: true, force: true));
        SetFilterCommand = new RelayCommand(p =>
        {
            if (p is string key) ApplyCategoryFilter(key);
        });
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        SelectPresetCommand = new RelayCommand(SelectPreset);
        OpenDataFolderCommand = new RelayCommand(() => OpenInExplorer(AppPaths.DataRoot));
        OpenLogFileCommand = new RelayCommand(OpenLogFile);
        OpenUserGuideCommand = new RelayCommand(OpenUserGuide);
        ResetSettingsCommand = new RelayCommand(ResetSettings);
    }

    // ---------------------------------------------------------------- collections
    public ObservableCollection<WallpaperItem> AllWallpapers { get; } = new();
    public ObservableCollection<WallpaperItem> VisibleWallpapers { get; } = new();
    public ObservableCollection<WallpaperItem> FavoriteWallpapers { get; } = new();
    public ObservableCollection<WallpaperItem> ImportedWallpapers { get; } = new();
    public ObservableCollection<FilterChip> FilterChips { get; } = new();
    public ObservableCollection<CategoryTile> CategoryTiles { get; } = new();
    public ObservableCollection<PresetOption> Presets { get; } = new();
    public ObservableCollection<SortChoice> SortChoices { get; } = new()
    {
        new SortChoice("NameAsc", "Name A – Z"),
        new SortChoice("NameDesc", "Name Z – A"),
        new SortChoice("Newest", "Newest first"),
        new SortChoice("Oldest", "Oldest first"),
        new SortChoice("Category", "By category")
    };

    public ObservableCollection<MonitorChoice> MonitorChoices
    {
        get => _monitorChoices;
        private set => Set(ref _monitorChoices, value);
    }

    private void BuildFilterChips()
    {
        foreach (var key in CategoryCatalog.FilterNames)
        {
            var label = key == CategoryCatalog.All ? "All" : CategoryCatalog.DisplayNameFor(key);
            var symbol = key == CategoryCatalog.All ? "✧" : CategoryCatalog.SymbolFor(key);
            FilterChips.Add(new FilterChip { Key = key, Label = label, Symbol = symbol });
        }
    }

    private void BuildCategoryTiles()
    {
        foreach (var info in CategoryCatalog.Categories)
        {
            CategoryTiles.Add(new CategoryTile
            {
                Category = info.Key,
                DisplayName = info.DisplayName,
                Symbol = info.Symbol,
                Description = info.Description
            });
        }
    }

    private void BuildPresets()
    {
        Presets.Add(new PresetOption
        {
            Preset = PerformancePreset.Automatic,
            Title = "Automatic",
            ShortDescription = "Adapts to power",
            Description = PerformancePolicy.LongDescription(PerformancePreset.Automatic),
            Glyph = "\uE945",
            AccentHex = "#45C8FF",
            AccentBrush = SolidBrush("#45C8FF"),
            AccentSoftBrush = SoftBrush("#45C8FF", 40)
        });
        Presets.Add(new PresetOption
        {
            Preset = PerformancePreset.BatterySaver,
            Title = "Battery Saver",
            ShortDescription = "Lowest background work",
            Description = PerformancePolicy.LongDescription(PerformancePreset.BatterySaver),
            Glyph = "\uE850",
            AccentHex = "#41D6A0",
            AccentBrush = SolidBrush("#41D6A0"),
            AccentSoftBrush = SoftBrush("#41D6A0", 40)
        });
        Presets.Add(new PresetOption
        {
            Preset = PerformancePreset.Balanced,
            Title = "Balanced",
            ShortDescription = "Smooth everyday motion",
            Description = PerformancePolicy.LongDescription(PerformancePreset.Balanced),
            Glyph = "\uE9D9",
            AccentHex = "#6AA9FF",
            AccentBrush = SolidBrush("#6AA9FF"),
            AccentSoftBrush = SoftBrush("#6AA9FF", 40)
        });
        Presets.Add(new PresetOption
        {
            Preset = PerformancePreset.HighQuality,
            Title = "High Quality",
            ShortDescription = "Full visual quality",
            Description = PerformancePolicy.LongDescription(PerformancePreset.HighQuality),
            Glyph = "\uE735",
            AccentHex = "#B07CFF",
            AccentBrush = SolidBrush("#B07CFF"),
            AccentSoftBrush = SoftBrush("#B07CFF", 40)
        });
        foreach (var preset in Presets) preset.IsSelected = preset.Preset == Settings.PerformancePreset;
    }

    // ---------------------------------------------------------------- brushes
    private static readonly Brush SuccessBrush = SolidBrush("#41D6A0");
    private static readonly Brush WarningBrush = SolidBrush("#FFB454");
    private static readonly Brush DangerBrush = SolidBrush("#FF5D7A");
    private static readonly Brush MutedBrush = SolidBrush("#6D879F");
    private static readonly Brush CyanBrush = SolidBrush("#45C8FF");
    private static readonly Brush HostLiveBackgroundBrush = SoftBrush("#41D6A0", 28);
    private static readonly Brush HostPausedBackgroundBrush = SoftBrush("#FFB454", 30);
    private static readonly Brush HostErrorBackgroundBrush = SoftBrush("#FF5D7A", 32);
    private static readonly Brush HostIdleBackgroundBrush = SoftBrush("#93ACC4", 22);

    private static Brush SolidBrush(string hex)
    {
        var brush = new SolidColorBrush(UiBrushes.HexColor(hex));
        brush.Freeze();
        return brush;
    }

    private static Brush SoftBrush(string hex, byte alpha)
    {
        var c = UiBrushes.HexColor(hex);
        var brush = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        brush.Freeze();
        return brush;
    }

    // ---------------------------------------------------------------- initialization
    public async Task InitializeAsync()
    {
        if (_shutdown) return;
        if (_initialized)
        {
            // Already bootstrapped (for example a second startup call); still make sure
            // restore and background state are active without re-scanning the library.
            BeginRestoreLastWallpaper();
            UpdateMonitorActivity();
            return;
        }
        _initialized = true;
        AppLog.Info("Z8Wall initializing.");

        if (!string.IsNullOrEmpty(_settingsService.LoadWarning))
        {
            ShowToast(_settingsService.LoadWarning, true);
        }

        _power = PowerInfo.Get();
        UpdatePowerBindings();

        // Keep the registry Run entry in sync with the persisted preference, including
        // updating the path when the portable folder is moved or a new build is installed.
        try
        {
            var registered = StartupService.IsEnabled();
            if (Settings.StartWithWindows != registered ||
                (Settings.StartWithWindows && !StartupService.PointsToCurrentExecutable()))
            {
                if (!StartupService.SetEnabled(Settings.StartWithWindows, out var startupError) && startupError is not null)
                    AppLog.Warn("Startup preference sync failed: " + startupError);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Startup preference sync failed: " + ex.Message);
        }

        await RefreshLibraryAsync(showErrors: true);

        // If the saved category filter has no wallpapers (for example after the bundled
        // collection changed), fall back to All so the library never looks empty by accident.
        var selectedCategory = Settings.SelectedCategory;
        if (!string.Equals(selectedCategory, CategoryCatalog.All, StringComparison.OrdinalIgnoreCase) &&
            !AllWallpapers.Any(w => string.Equals(w.Category, selectedCategory, StringComparison.OrdinalIgnoreCase)))
        {
            Settings.SelectedCategory = CategoryCatalog.All;
            SyncFilterFromSettings();
            AppLog.Info($"Selected category '{selectedCategory}' is empty; showing All wallpapers.");
        }

        var selected = FindById(Settings.SelectedWallpaperId);
        if (selected is null && string.IsNullOrEmpty(Settings.SelectedWallpaperId) && AllWallpapers.Count > 0)
        {
            selected = AllWallpapers[0];
        }
        if (selected is not null)
        {
            SelectWallpaperInternal(selected, persist: true);
        }
        else if (!string.IsNullOrEmpty(Settings.SelectedWallpaperId))
        {
            Settings.SelectedWallpaperId = string.Empty;
            OnPropertyChanged(nameof(PreviewStatusText));
        }

        // Restore after the library is loaded: FindById works against a populated collection,
        // and Explorer has had time to create the desktop window during startup.
        BeginRestoreLastWallpaper();

        ApplyPerformancePolicy();
        _pauseTimer.Interval = TimeSpan.FromMilliseconds(UiActive ? 900 : 1500);
        _pauseTimer.Start();
        RunPauseEvaluation();
        UpdateMonitorActivity();
        _library.StartWatching();
        try
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnSystemDisplaySettingsChanged;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Display change subscription failed: " + ex.Message);
        }

        AppLog.Info("Initialization complete.");
    }

    /// <summary>
    /// Restores the last applied wallpaper (validated against the loaded library) with bounded
    /// retries while Explorer finishes starting after sign-in. Falls back to the selected or
    /// first available wallpaper when nothing has been applied yet.
    /// </summary>
    private void BeginRestoreLastWallpaper()
    {
        if (_shutdown || _restoreStarted || !Settings.AutoRestoreLastWallpaper) return;
        _restoreStarted = true;

        WallpaperItem? candidate = null;
        if (!string.IsNullOrWhiteSpace(Settings.LastAppliedWallpaperId))
        {
            candidate = FindById(Settings.LastAppliedWallpaperId);
            if (candidate is null)
            {
                AppLog.Warn("Last applied wallpaper was not found in the library: " + Settings.LastAppliedWallpaperId);
                Settings.LastAppliedWallpaperId = string.Empty;
            }
            else if (!File.Exists(candidate.FilePath))
            {
                AppLog.Warn("Last applied wallpaper file is missing: " + candidate.FilePath);
                Settings.LastAppliedWallpaperId = string.Empty;
                candidate = null;
            }
        }

        if (candidate is null)
        {
            candidate = FindById(Settings.SelectedWallpaperId);
            if (candidate is not null && !File.Exists(candidate.FilePath)) candidate = null;
        }
        if (candidate is null)
        {
            candidate = AllWallpapers.FirstOrDefault(i => File.Exists(i.FilePath));
        }
        if (candidate is null)
        {
            AppLog.Info("No wallpaper available to restore.");
            return;
        }

        _restoreCandidate = candidate;
        _restorePending = true;
        _ = RestoreWallpaperAsync(candidate);
    }

    private async Task RestoreWallpaperAsync(WallpaperItem candidate)
    {
        var maxAttempts = Settings.RetryRestoreOnFailure ? 6 : 1;
        var delayMs = 1800;
        try
        {
            await Task.Delay(delayMs);
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                if (_shutdown || !_restorePending) return;
                if (!File.Exists(candidate.FilePath))
                {
                    AppLog.Warn("Restore candidate file missing: " + candidate.FilePath);
                    return;
                }
                if (string.Equals(_host.CurrentWallpaper?.Id, candidate.Id, StringComparison.OrdinalIgnoreCase) && _host.IsApplied)
                {
                    Settings.LastAppliedWallpaperId = candidate.Id;
                    return;
                }

                _host.SetPlaybackSettings(Settings.Volume, Settings.IsMuted, Settings.Loop);
                _host.SetManualPaused(IsManualPaused);
                _host.SetAutoPause(_pauseDecision);

                if (_host.Apply(candidate, Settings.MonitorPreference))
                {
                    Settings.LastAppliedWallpaperId = candidate.Id;
                    AppLog.Info(attempt == 1
                        ? "Restored last applied wallpaper: " + candidate.Id
                        : $"Restored last applied wallpaper (attempt {attempt}): {candidate.Id}");
                    return;
                }

                AppLog.Warn($"Restore attempt {attempt}/{maxAttempts} failed for '{candidate.Id}': {_host.Status.Message}");
                if (attempt == maxAttempts) break;
                delayMs = Math.Min(delayMs + 1200, 6000);
                await Task.Delay(delayMs);
            }
            AppLog.Error("Could not restore wallpaper after retries: " + candidate.Id);
        }
        catch (Exception ex)
        {
            AppLog.Error("Wallpaper restore error.", ex);
        }
        finally
        {
            _restoreCandidate = null;
            _restorePending = false;
            try
            {
                RestoreSettled?.Invoke();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Restore completion handler failed: " + ex.Message);
            }
        }
    }

    // ---------------------------------------------------------------- navigation
    public PageKey CurrentPage
    {
        get => _currentPage;
        set
        {
            if (!Set(ref _currentPage, value)) return;
            OnPropertyChanged(nameof(IsHomePage));
            OnPropertyChanged(nameof(IsLibraryPage));
            OnPropertyChanged(nameof(IsMyWallpapersPage));
            OnPropertyChanged(nameof(IsPerformancePage));
            OnPropertyChanged(nameof(IsSettingsPage));
            OnPropertyChanged(nameof(IsAboutPage));
            (PageTitle, PageSubtitle) = value switch
            {
                PageKey.Home => ("Home", "Your desktop, in motion."),
                PageKey.Library => ("Wallpaper Library", "Browse every animated wallpaper in your collection."),
                PageKey.MyWallpapers => ("My Wallpapers", "Your favorites and the videos you imported."),
                PageKey.Performance => ("Performance", "Presets, live telemetry and auto-pause behavior."),
                PageKey.Settings => ("Settings", "Playback, desktop, startup and background preferences."),
                PageKey.About => ("About", "Z8Wall by Zyo Studio."),
                _ => ("Z8Wall", string.Empty)
            };
            RaiseShouldPreviewPlay();
            UpdateMonitorActivity();
        }
    }

    /// <summary>True while the main window exists and is visible (not minimized or hidden to tray).</summary>
    public bool UiActive => _uiActive;

    /// <summary>
    /// Called by the app when the main window is shown or hidden/minimized. The preview only
    /// decodes while the window is visible on Home; background/hidden use stays light.
    /// </summary>
    public void SetUiActive(bool active)
    {
        if (_shutdown || _uiActive == active) return;
        _uiActive = active;
        OnPropertyChanged(nameof(UiActive));
        RaiseShouldPreviewPlay();
        _pauseTimer.Interval = TimeSpan.FromMilliseconds(active ? 900 : 1500);
        UpdateMonitorActivity();
        if (active)
        {
            _ = LoadMissingThumbnailsAsync();
        }
        else if (_host.CurrentWallpaper is null && _currentWallpaper is null)
        {
            _pauseTimer.Stop();
        }
    }

    /// <summary>Drops UI-only image caches after the hidden window has been released.</summary>
    public void ReleaseUiResources()
    {
        if (_shutdown) return;
        foreach (var item in AllWallpapers)
        {
            if (item.Thumbnail is not null) item.Thumbnail = null;
        }
        foreach (var tile in CategoryTiles)
        {
            if (tile.Cover is not null) tile.Cover = null;
        }
        _thumbnailMemory.Clear();
        _cpuSamples.Clear();
        _ramSamples.Clear();
        if (_cpuHistory.Count > 0) CpuHistory = Array.Empty<double>();
        if (_ramHistory.Count > 0) RamHistory = Array.Empty<double>();
    }

    private void UpdateMonitorActivity()
    {
        if (_shutdown) return;
        var needTelemetry = _uiActive && (IsHomePage || IsPerformancePage);
        if (needTelemetry)
        {
            if (!_monitor.IsRunning)
            {
                _monitor.Start(PerformancePolicy.TelemetryIntervalMs(Settings.PerformancePreset, _power));
            }
            else
            {
                _monitor.SetInterval(PerformancePolicy.TelemetryIntervalMs(Settings.PerformancePreset, _power));
            }
        }
        else if (_monitor.IsRunning)
        {
            _monitor.Stop();
        }
    }

    public string PageTitle { get => _pageTitle; private set => Set(ref _pageTitle, value); }
    public string PageSubtitle { get => _pageSubtitle; private set => Set(ref _pageSubtitle, value); }
    public bool IsHomePage => _currentPage == PageKey.Home;
    public bool IsLibraryPage => _currentPage == PageKey.Library;
    public bool IsMyWallpapersPage => _currentPage == PageKey.MyWallpapers;
    public bool IsPerformancePage => _currentPage == PageKey.Performance;
    public bool IsSettingsPage => _currentPage == PageKey.Settings;
    public bool IsAboutPage => _currentPage == PageKey.About;

    private void Navigate(object? parameter)
    {
        var page = parameter switch
        {
            PageKey key => key,
            string text when Enum.TryParse<PageKey>(text, ignoreCase: true, out var parsed) => parsed,
            _ => PageKey.Home
        };
        CurrentPage = page;
        if (page is PageKey.Library or PageKey.MyWallpapers)
        {
            _ = RefreshLibraryAsync(showErrors: false);
        }
    }

    // ---------------------------------------------------------------- library refresh
    private async Task RefreshLibraryAsync(bool showErrors = false, bool force = false)
    {
        if (_shutdown) return;
        if (_refreshing)
        {
            _refreshPending = true;
            return;
        }
        if (!force && Environment.TickCount64 - _lastScanTick < 1500 && AllWallpapers.Count > 0)
        {
            return;
        }

        _refreshing = true;
        IsLibraryBusy = true;
        try
        {
            var items = await _library.ScanAsync();
            if (_shutdown) return;
            _lastScanTick = Environment.TickCount64;
            MergeLibrary(items);
        }
        catch (Exception ex)
        {
            AppLog.Error("Library refresh failed.", ex);
            if (showErrors) ShowToast("Couldn't scan your wallpaper folders. " + ex.Message, true);
        }
        finally
        {
            _refreshing = false;
            IsLibraryBusy = false;
            if (_refreshPending && !_shutdown)
            {
                _refreshPending = false;
                _ = RefreshLibraryAsync();
            }
        }
    }

    private void MergeLibrary(IReadOnlyList<WallpaperItem> items)
    {
        var oldCurrent = _currentWallpaper;
        var oldAppliedId = _host.CurrentWallpaper?.Id;

        AllWallpapers.Clear();
        foreach (var item in items)
        {
            if (_thumbnailMemory.TryGetValue(ThumbnailKey(item), out var cached))
            {
                item.Thumbnail = cached;
            }
            AllWallpapers.Add(item);
        }

        // Prune thumbnail memory for items that no longer exist.
        var validKeys = new HashSet<string>(AllWallpapers.Select(ThumbnailKey), StringComparer.OrdinalIgnoreCase);
        foreach (var key in _thumbnailMemory.Keys.Where(k => !validKeys.Contains(k)).ToList())
        {
            _thumbnailMemory.Remove(key);
        }

        var matchedCurrent = oldCurrent is null ? null : FindById(oldCurrent.Id);
        if (oldCurrent is not null)
        {
            if (matchedCurrent is null)
            {
                // The previewed wallpaper disappeared (deleted or moved).
                PreviewUnloadRequested?.Invoke();
                _currentWallpaper = null;
                _previewFailed = false;
                _previewEnded = false;
                PreviewFailedMessage = string.Empty;
                Settings.SelectedWallpaperId = string.Empty;
                OnPropertyChanged(nameof(CurrentWallpaper));
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(HasNoSelection));
                RaiseShouldPreviewPlay();
                if (string.Equals(oldAppliedId, oldCurrent.Id, StringComparison.OrdinalIgnoreCase) && _host.IsApplied)
                {
                    _host.Stop();
                    Settings.LastAppliedWallpaperId = string.Empty;
                }
            }
            else
            {
                _currentWallpaper = matchedCurrent;
                OnPropertyChanged(nameof(CurrentWallpaper));
                if (matchedCurrent.FileModifiedUtc != oldCurrent.FileModifiedUtc || matchedCurrent.FileSizeBytes != oldCurrent.FileSizeBytes)
                {
                    _previewFailed = false;
                    _previewEnded = false;
                    PreviewFailedMessage = string.Empty;
                    RaiseShouldPreviewPlay();
                    if (matchedCurrent.IsImported) PreviewLoadRequested?.Invoke(matchedCurrent);
                }
            }
        }

        RebuildLibraryViews();
        _ = LoadMissingThumbnailsAsync();
    }

    private void RebuildLibraryViews()
    {
        foreach (var chip in FilterChips)
        {
            chip.Count = string.Equals(chip.Key, CategoryCatalog.All, StringComparison.OrdinalIgnoreCase)
                ? AllWallpapers.Count
                : AllWallpapers.Count(i => string.Equals(i.Category, chip.Key, StringComparison.OrdinalIgnoreCase));
            chip.IsSelected = string.Equals(chip.Key, _filterCategory, StringComparison.OrdinalIgnoreCase);
        }

        ApplyFilterAndSort();
        RebuildMyWallpapers();
        foreach (var tile in CategoryTiles) UpdateCategoryTile(tile);
    }

    private static string ThumbnailKey(WallpaperItem item) =>
        $"{item.Id.ToLowerInvariant()}|{item.FileModifiedUtc.Ticks}";

    private WallpaperItem? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return AllWallpapers.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private async Task LoadMissingThumbnailsAsync()
    {
        if (_shutdown || !_uiActive) return;
        var pending = AllWallpapers.Where(i => i.Thumbnail is null).ToList();
        if (pending.Count == 0) return;
        if (_thumbWorkerRunning)
        {
            _thumbWorkerAgain = true;
            return;
        }

        _thumbWorkerRunning = true;
        try
        {
            foreach (var item in pending)
            {
                if (_shutdown || !_uiActive) break;
                if (!AllWallpapers.Contains(item) || item.Thumbnail is not null) continue;

                ImageSource image;
                try
                {
                    image = await StaRunner.RunAsync(() => ThumbnailService.GetOrCreate(item));
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Thumbnail generation failed for '{item.Id}': {ex.Message}");
                    image = ThumbnailService.CreateFallback(item);
                }

                if (_shutdown || !AllWallpapers.Contains(item)) continue;
                _thumbnailMemory[ThumbnailKey(item)] = image;
                item.Thumbnail = image;
                UpdateCategoryTileFor(item.Category);
            }
        }
        finally
        {
            _thumbWorkerRunning = false;
            if (_thumbWorkerAgain && !_shutdown && _uiActive)
            {
                _thumbWorkerAgain = false;
                _ = LoadMissingThumbnailsAsync();
            }
        }
    }

    private void UpdateCategoryTileFor(string category)
    {
        var tile = CategoryTiles.FirstOrDefault(t => string.Equals(t.Category, category, StringComparison.OrdinalIgnoreCase));
        if (tile is not null) UpdateCategoryTile(tile);
    }

    private void UpdateCategoryTile(CategoryTile tile)
    {
        var items = AllWallpapers.Where(i => string.Equals(i.Category, tile.Category, StringComparison.OrdinalIgnoreCase)).ToList();
        var cover = items.FirstOrDefault(i => i.Thumbnail is not null)?.Thumbnail;
        tile.Update(items.Count, cover);
    }

    private void OnLibraryChangedExternally()
    {
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (_shutdown) return;
            AppLog.Info("Library folder change detected; refreshing.");
            _ = RefreshLibraryAsync();
        }));
    }

    // ---------------------------------------------------------------- filtering & sorting
    public string FilterCategory => _filterCategory;

    public string SearchText
    {
        get => _searchText;
        set
        {
            var normalized = value ?? string.Empty;
            if (!Set(ref _searchText, normalized)) return;
            ApplyFilterAndSort();
        }
    }

    public SortChoice SelectedSortChoice
    {
        get => _selectedSort;
        set
        {
            if (value is null) return;
            if (Set(ref _selectedSort, value)) ApplyFilterAndSort();
        }
    }

    public bool HasVisibleWallpapers
    {
        get => _hasVisibleWallpapers;
        private set
        {
            if (!Set(ref _hasVisibleWallpapers, value)) return;
            OnPropertyChanged(nameof(ShowLibraryEmptyState));
        }
    }

    public bool ShowLibraryEmptyState => !_hasVisibleWallpapers;
    public bool IsLibraryCompletelyEmpty => AllWallpapers.Count == 0;

    public bool IsLibraryBusy
    {
        get => _isLibraryBusy;
        private set => Set(ref _isLibraryBusy, value);
    }

    public string EmptyStateTitle { get => _emptyStateTitle; private set => Set(ref _emptyStateTitle, value); }
    public string EmptyStateText { get => _emptyStateText; private set => Set(ref _emptyStateText, value); }
    public string LibrarySummaryText { get => _librarySummaryText; private set => Set(ref _librarySummaryText, value); }
    public bool HasActiveFilters => _filterCategory != CategoryCatalog.All || !string.IsNullOrWhiteSpace(_searchText);

    private void ApplyCategoryFilter(string key)
    {
        if (!CategoryCatalog.FilterNames.Contains(key, StringComparer.OrdinalIgnoreCase)) return;
        var canonical = CategoryCatalog.FilterNames.First(c => string.Equals(c, key, StringComparison.OrdinalIgnoreCase));
        Settings.SelectedCategory = canonical;
        if (string.Equals(_filterCategory, canonical, StringComparison.OrdinalIgnoreCase)) SyncFilterFromSettings();
    }

    private void SyncFilterFromSettings()
    {
        var category = Settings.SelectedCategory;
        if (!CategoryCatalog.FilterNames.Contains(category, StringComparer.OrdinalIgnoreCase))
            category = CategoryCatalog.All;
        if (!string.Equals(_filterCategory, category, StringComparison.Ordinal))
        {
            _filterCategory = category;
            OnPropertyChanged(nameof(FilterCategory));
        }
        foreach (var chip in FilterChips)
        {
            chip.IsSelected = string.Equals(chip.Key, _filterCategory, StringComparison.OrdinalIgnoreCase);
        }
        ApplyFilterAndSort();
    }

    private void ClearFilters()
    {
        _searchText = string.Empty;
        OnPropertyChanged(nameof(SearchText));
        Settings.SelectedCategory = CategoryCatalog.All;
        if (string.Equals(_filterCategory, CategoryCatalog.All, StringComparison.OrdinalIgnoreCase))
        {
            SyncFilterFromSettings();
        }
    }

    private void ApplyFilterAndSort()
    {
        IEnumerable<WallpaperItem> query = AllWallpapers;

        if (!string.Equals(_filterCategory, CategoryCatalog.All, StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(i => string.Equals(i.Category, _filterCategory, StringComparison.OrdinalIgnoreCase));
        }

        var search = _searchText.Trim();
        if (search.Length > 0)
        {
            query = query.Where(i =>
                i.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.Description.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.Category.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        query = _selectedSort.Key switch
        {
            "NameDesc" => query.OrderByDescending(i => i.Name, StringComparer.OrdinalIgnoreCase),
            "Newest" => query.OrderByDescending(i => i.AddedUtc).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
            "Oldest" => query.OrderBy(i => i.AddedUtc).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
            "Category" => query.OrderBy(i => CategoryCatalog.OrderOf(i.Category)).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase),
            _ => query.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
        };

        var result = query.ToList();
        VisibleWallpapers.Clear();
        foreach (var item in result) VisibleWallpapers.Add(item);

        HasVisibleWallpapers = result.Count > 0;

        if (AllWallpapers.Count == 0)
        {
            EmptyStateTitle = "Your library is empty";
            EmptyStateText = $"Import an MP4 video or drop files into {AppPaths.WallpapersRoot}, then press Refresh.";
        }
        else if (result.Count == 0)
        {
            EmptyStateTitle = "No wallpapers match";
            EmptyStateText = search.Length > 0
                ? $"Nothing matched “{search}”. Try another search or clear the filters."
                : "There are no wallpapers in this category yet. Try another category or import a video.";
        }

        var parts = new List<string>();
        if (result.Count == AllWallpapers.Count)
            parts.Add($"{AllWallpapers.Count} wallpaper{(AllWallpapers.Count == 1 ? string.Empty : "s")}");
        else
            parts.Add($"{result.Count} of {AllWallpapers.Count} wallpapers");
        if (_filterCategory != CategoryCatalog.All) parts.Add(CategoryCatalog.DisplayNameFor(_filterCategory));
        if (search.Length > 0) parts.Add($"“{search}”");
        LibrarySummaryText = string.Join("  ·  ", parts);
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(IsLibraryCompletelyEmpty));
    }

    private void RebuildMyWallpapers()
    {
        FavoriteWallpapers.Clear();
        foreach (var item in AllWallpapers.Where(i => i.IsFavorite).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            FavoriteWallpapers.Add(item);

        ImportedWallpapers.Clear();
        foreach (var item in AllWallpapers.Where(i => i.IsImported)
                     .OrderByDescending(i => i.AddedUtc).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            ImportedWallpapers.Add(item);

        HasFavorites = FavoriteWallpapers.Count > 0;
        HasImported = ImportedWallpapers.Count > 0;
        OnPropertyChanged(nameof(HasAnyMyWallpapers));
        MyWallpapersSummary = $"{FavoriteWallpapers.Count} favorite{(FavoriteWallpapers.Count == 1 ? string.Empty : "s")}  ·  {ImportedWallpapers.Count} imported";
    }

    public bool HasFavorites
    {
        get => _hasFavorites;
        private set
        {
            if (!Set(ref _hasFavorites, value)) return;
            OnPropertyChanged(nameof(HasAnyMyWallpapers));
        }
    }

    public bool HasImported
    {
        get => _hasImported;
        private set
        {
            if (!Set(ref _hasImported, value)) return;
            OnPropertyChanged(nameof(HasAnyMyWallpapers));
        }
    }

    public bool HasAnyMyWallpapers => _hasFavorites || _hasImported;
    public string MyWallpapersSummary { get => _myWallpapersSummary; private set => Set(ref _myWallpapersSummary, value); }

    // ---------------------------------------------------------------- import / favorite / delete
    private async Task ImportVideosAsync()
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import video wallpaper",
                Filter = "MP4 videos (*.mp4)|*.mp4",
                Multiselect = true,
                CheckFileExists = true
            };
            if (dialog.ShowDialog(Application.Current.MainWindow) != true) return;
            await ImportFilesAsync(dialog.FileNames);
        }
        catch (Exception ex)
        {
            AppLog.Error("Import dialog failed.", ex);
            ShowToast("Couldn't open the file picker. " + ex.Message, true);
        }
    }

    public async Task ImportFilesAsync(IEnumerable<string> files)
    {
        var list = files.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        if (list.Count == 0) return;

        try
        {
            ShowToast(list.Count == 1 ? "Importing video…" : $"Importing {list.Count} videos…");
            var results = await _library.ImportFilesAsync(list);
            var ok = results.Where(r => r.Success).ToList();
            var failed = results.Where(r => !r.Success).ToList();

            await RefreshLibraryAsync(force: true);

            if (ok.Count > 0)
            {
                var firstPath = ok[0].ImportedPath!;
                var firstItem = FindById($"{CategoryCatalog.Imported}/{Path.GetFileName(firstPath)}");
                if (firstItem is not null) SelectWallpaperInternal(firstItem, persist: true);

                if (failed.Count == 0)
                {
                    var firstName = Path.GetFileNameWithoutExtension(ok[0].ImportedPath!);
                    ShowToast(ok.Count == 1 ? $"Imported “{firstName}”." : $"Imported {ok.Count} wallpapers.");
                }
                else
                {
                    ShowToast($"Imported {ok.Count} of {results.Count}. {failed[0].Error}", true);
                }
            }
            else if (failed.Count > 0)
            {
                ShowToast(failed[0].Error ?? "Import failed.", true);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Import failed.", ex);
            ShowToast("Import failed: " + ex.Message, true);
        }
    }

    private void ToggleFavorite(WallpaperItem item)
    {
        var favorites = Settings.Favorites;
        var wasFavorite = favorites.Contains(item.Id, StringComparer.OrdinalIgnoreCase);
        if (wasFavorite)
        {
            favorites.RemoveAll(f => string.Equals(f, item.Id, StringComparison.OrdinalIgnoreCase));
            item.IsFavorite = false;
        }
        else
        {
            favorites.Add(item.Id);
            item.IsFavorite = true;
        }
        Settings.RaiseFavoritesChanged();
        RebuildMyWallpapers();
        ScheduleSave();
        ShowToast(wasFavorite ? $"Removed “{item.Name}” from favorites." : $"Added “{item.Name}” to favorites.");
    }

    private async Task DeleteWallpaperAsync(WallpaperItem item)
    {
        try
        {
            if (!item.IsImported)
            {
                ShowToast("Bundled wallpapers can't be deleted. Remove it from favorites instead.");
                return;
            }

            var owner = Application.Current.MainWindow;
            var confirm = MessageBox.Show(
                owner,
                $"Delete “{item.Name}” from your library?\n\nThe imported video file will be removed from:\n{Path.Combine(AppPaths.WallpapersRoot, CategoryCatalog.Imported)}",
                "Delete wallpaper",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;

            var wasCurrent = string.Equals(_currentWallpaper?.Id, item.Id, StringComparison.OrdinalIgnoreCase);
            var wasApplied = string.Equals(_host.CurrentWallpaper?.Id, item.Id, StringComparison.OrdinalIgnoreCase);

            if (wasApplied)
            {
                _host.Stop();
                Settings.LastAppliedWallpaperId = string.Empty;
            }

            var (ok, error) = _library.Delete(item);
            if (!ok)
            {
                ShowToast(error ?? "Could not delete the wallpaper.", true);
                return;
            }

            if (wasCurrent)
            {
                PreviewUnloadRequested?.Invoke();
                _currentWallpaper = null;
                _previewFailed = false;
                _previewEnded = false;
                PreviewFailedMessage = string.Empty;
                Settings.SelectedWallpaperId = string.Empty;
                OnPropertyChanged(nameof(CurrentWallpaper));
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(HasNoSelection));
                RaiseShouldPreviewPlay();
            }

            if (Settings.Favorites.RemoveAll(f => string.Equals(f, item.Id, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                Settings.RaiseFavoritesChanged();
            }
            foreach (var key in _thumbnailMemory.Keys.Where(k => k.StartsWith(item.Id + "|", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _thumbnailMemory.Remove(key);
            }

            await RefreshLibraryAsync(force: true);
            ShowToast($"Deleted “{item.Name}”.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Delete flow failed.", ex);
            ShowToast("Could not delete the wallpaper: " + ex.Message, true);
        }
    }

    // ---------------------------------------------------------------- selection & preview
    public WallpaperItem? CurrentWallpaper => _currentWallpaper;
    public bool HasSelection => _currentWallpaper is not null;
    public bool HasNoSelection => _currentWallpaper is null;
    public bool IsManualPaused => _isManualPaused;
    public bool IsAutoPaused => _isAutoPaused;
    public string PauseReason => _pauseReason;
    public string PauseDetail => _pauseDetail;
    public string PreviewFailedMessage { get => _previewFailedMessage; private set { if (Set(ref _previewFailedMessage, value)) OnPropertyChanged(nameof(HasPreviewError)); } }
    public bool HasPreviewError => !string.IsNullOrEmpty(_previewFailedMessage);
    public bool ShouldPreviewStayLoaded => _uiActive && IsHomePage && !_isAutoPaused;
    public bool ShouldPreviewPlay => ShouldPreviewStayLoaded && _currentWallpaper is not null && !_previewFailed && !_previewEnded && !_isManualPaused;
    public string PlayPauseGlyph => ShouldPreviewPlay ? "\uE769" : "\uE768";
    public string PlayPauseTooltip => ShouldPreviewPlay ? "Pause playback" : "Play playback";

    public string PreviewStatusText
    {
        get
        {
            if (_currentWallpaper is null) return "Choose a wallpaper to preview";
            if (_previewFailed) return "Preview unavailable";
            if (_previewEnded) return "Preview finished · Loop is off";
            if (_isAutoPaused) return $"Auto-paused · {_pauseReason}";
            if (_isManualPaused) return "Paused by you";
            return "Playing in preview";
        }
    }

    public string PlaybackSummaryText => ShouldPreviewPlay ? "Playing" : "Paused";

    private void SelectWallpaperInternal(WallpaperItem item, bool persist)
    {
        var changed = _currentWallpaper is null || !string.Equals(_currentWallpaper.Id, item.Id, StringComparison.OrdinalIgnoreCase);
        _currentWallpaper = item;
        _previewFailed = false;
        _previewEnded = false;
        PreviewFailedMessage = string.Empty;
        if (persist) Settings.SelectedWallpaperId = item.Id;

        OnPropertyChanged(nameof(CurrentWallpaper));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasNoSelection));
        RaiseShouldPreviewPlay();

        if (changed) PreviewLoadRequested?.Invoke(item);
    }

    private void RaiseShouldPreviewPlay()
    {
        OnPropertyChanged(nameof(ShouldPreviewStayLoaded));
        OnPropertyChanged(nameof(ShouldPreviewPlay));
        OnPropertyChanged(nameof(PlayPauseGlyph));
        OnPropertyChanged(nameof(PlayPauseTooltip));
        OnPropertyChanged(nameof(PreviewStatusText));
        OnPropertyChanged(nameof(PlaybackSummaryText));
    }

    private void TogglePlay()
    {
        if (_currentWallpaper is null)
        {
            ShowToast("Choose a wallpaper first.");
            return;
        }

        if (_isAutoPaused)
        {
            ShowToast($"Playback is paused automatically ({_pauseReason}). It resumes when the condition clears.");
            return;
        }

        if (_previewFailed)
        {
            _previewFailed = false;
            _previewEnded = false;
            PreviewFailedMessage = string.Empty;
            if (_isManualPaused)
            {
                _isManualPaused = false;
                OnPropertyChanged(nameof(IsManualPaused));
                _host.SetManualPaused(false);
            }
            PreviewLoadRequested?.Invoke(_currentWallpaper);
            RaiseShouldPreviewPlay();
            return;
        }

        if (_previewEnded)
        {
            _previewEnded = false;
            SetManualPausedState(false);
            RaiseShouldPreviewPlay();
            PreviewRestartRequested?.Invoke();
            return;
        }

        SetManualPausedState(!_isManualPaused);
    }

    private void SetManualPausedState(bool value)
    {
        if (_isManualPaused == value) return;
        _isManualPaused = value;
        OnPropertyChanged(nameof(IsManualPaused));
        _host.SetManualPaused(value);
        RaiseShouldPreviewPlay();
    }

    private void SetAutoPausedState(bool value)
    {
        if (_isAutoPaused == value) return;
        _isAutoPaused = value;
        OnPropertyChanged(nameof(IsAutoPaused));
        RaiseShouldPreviewPlay();
    }

    /// <summary>Called by the preview player when a video could not be decoded.</summary>
    public void ReportPreviewFailure(string? detail)
    {
        if (_currentWallpaper is null) return;
        _previewFailed = true;
        PreviewFailedMessage = "This video can't be previewed. It may use a codec Windows doesn't support, or the file is damaged. Try another MP4.";
        AppLog.Warn($"Preview failed for '{_currentWallpaper.Id}': {detail}");
        RaiseShouldPreviewPlay();
        OnPropertyChanged(nameof(PreviewStatusText));
        ShowToast("Couldn't preview this video. It may be unsupported or damaged.", true);
    }

    public void ReportPreviewOpened()
    {
        if (_previewFailed) return;
        if (PreviewFailedMessage.Length > 0)
        {
            PreviewFailedMessage = string.Empty;
            RaiseShouldPreviewPlay();
        }
    }

    public void NotifyPreviewEnded()
    {
        if (_currentWallpaper is null) return;
        _previewEnded = true;
        RaiseShouldPreviewPlay();
    }

    public void NotifyPreviewStartedManually()
    {
        _previewEnded = false;
        RaiseShouldPreviewPlay();
    }

    // ---------------------------------------------------------------- apply to desktop
    private void ApplyToDesktop(WallpaperItem item)
    {
        try
        {
            // A manual apply supersedes any startup restore still waiting to retry.
            _restorePending = false;
            _restoreCandidate = null;
            if (!File.Exists(item.FilePath))
            {
                ShowToast($"The file for “{item.Name}” is missing. Refresh the library or choose another wallpaper.", true);
                return;
            }

            _host.SetPlaybackSettings(Settings.Volume, Settings.IsMuted, Settings.Loop);
            _host.SetManualPaused(IsManualPaused);
            _host.SetAutoPause(_pauseDecision);

            var ok = _host.Apply(item, Settings.MonitorPreference);
            if (ok)
            {
                Settings.LastAppliedWallpaperId = item.Id;
                ScheduleSave();
                ShowToast($"“{item.Name}” is now live on your desktop.");
            }
            // On failure the host reports a detailed error status (surfaced as a toast).
        }
        catch (Exception ex)
        {
            AppLog.Error("Apply failed.", ex);
            ShowToast("Couldn't apply the wallpaper: " + ex.Message, true);
        }
    }

    // ---------------------------------------------------------------- host status
    public DesktopHostStatus HostStatus => _hostStatus;
    public string HostStatusMessage => _hostStatus.Message;
    public string HostStatusDetail => _hostStatus.Detail;
    public bool HostIsLive => _hostStatus.State == DesktopHostState.Live;
    public bool HostIsPaused => _hostStatus.State == DesktopHostState.Paused;
    public bool HostIsError => _hostStatus.State == DesktopHostState.Error;
    public bool HostIsIdle => _hostStatus.State == DesktopHostState.Idle;
    public Brush HostStateBrush => _hostStatus.State switch
    {
        DesktopHostState.Live => SuccessBrush,
        DesktopHostState.Paused => WarningBrush,
        DesktopHostState.Error => DangerBrush,
        _ => MutedBrush
    };
    public Brush HostStateBackgroundBrush => _hostStatus.State switch
    {
        DesktopHostState.Live => HostLiveBackgroundBrush,
        DesktopHostState.Paused => HostPausedBackgroundBrush,
        DesktopHostState.Error => HostErrorBackgroundBrush,
        _ => HostIdleBackgroundBrush
    };
    public string HostStatusGlyph => _hostStatus.State switch
    {
        DesktopHostState.Live => "\uE73E",
        DesktopHostState.Paused => "\uE769",
        DesktopHostState.Error => "\uE783",
        _ => "\uE946"
    };

    private void OnHostStatusChanged(DesktopHostStatus status)
    {
        if (_shutdown) return;
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(new Action(() => OnHostStatusChanged(status)));
            return;
        }

        var previous = _hostStatus;
        _hostStatus = status;
        OnPropertyChanged(nameof(HostStatus));
        OnPropertyChanged(nameof(HostStatusMessage));
        OnPropertyChanged(nameof(HostStatusDetail));
        OnPropertyChanged(nameof(HostIsLive));
        OnPropertyChanged(nameof(HostIsPaused));
        OnPropertyChanged(nameof(HostIsError));
        OnPropertyChanged(nameof(HostIsIdle));
        OnPropertyChanged(nameof(HostStateBrush));
        OnPropertyChanged(nameof(HostStateBackgroundBrush));
        OnPropertyChanged(nameof(HostStatusGlyph));

        if (status.State == DesktopHostState.Live)
        {
            var appliedId = _host.CurrentWallpaper?.Id;
            if (!string.IsNullOrEmpty(appliedId) && !string.Equals(Settings.LastAppliedWallpaperId, appliedId, StringComparison.OrdinalIgnoreCase))
            {
                Settings.LastAppliedWallpaperId = appliedId;
            }
        }
        else if (status.State == DesktopHostState.Error)
        {
            var changedError = previous.State != DesktopHostState.Error || previous.Message != status.Message || previous.Detail != status.Detail;
            // Avoid toasts/log noise while the app starts hidden in the tray; restore retries are logged separately.
            if (_uiActive && changedError && status.Message != "Waiting for the desktop to come back")
            {
                ShowToast($"{status.Message}. {status.Detail}", true);
            }
        }
    }

    private void OnMonitorPreferenceCorrected()
    {
        _dispatcher.BeginInvoke(new Action(() =>
        {
            if (_shutdown) return;
            var corrected = _host.EffectiveMonitorPreference;
            if (!string.Equals(Settings.MonitorPreference, corrected, StringComparison.OrdinalIgnoreCase))
            {
                Settings.MonitorPreference = corrected;
                RefreshMonitors();
                ShowToast("That display is no longer connected. Using all displays instead.");
            }
        }));
    }

    private void OnSystemDisplaySettingsChanged(object? sender, EventArgs e)
    {
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_shutdown) return;
                RefreshMonitors();
                OnPropertyChanged(nameof(MonitorSummary));
            }));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Display refresh failed: " + ex.Message);
        }
    }

    // ---------------------------------------------------------------- monitors
    public string MonitorSummary
    {
        get
        {
            var displays = DisplayService.GetMonitors().Count;
            return $"{displays} display{(displays == 1 ? string.Empty : "s")} detected · {DisplayService.DisplayNameFor(Settings.MonitorPreference)}";
        }
    }

    private void RefreshMonitors()
    {
        var choices = new List<MonitorChoice> { new("All", "All displays (span together)") };
        foreach (var monitor in DisplayService.GetMonitors())
        {
            choices.Add(new MonitorChoice(monitor.DeviceName, monitor.Label));
        }

        if (!choices.Any(c => string.Equals(c.DeviceName, Settings.MonitorPreference, StringComparison.OrdinalIgnoreCase)))
        {
            Settings.MonitorPreference = "All";
        }

        MonitorChoices = new ObservableCollection<MonitorChoice>(choices);
        OnPropertyChanged(nameof(MonitorSummary));
    }

    // ---------------------------------------------------------------- pause / performance
    private void RunPauseEvaluation()
    {
        if (_shutdown) return;

        try
        {
            _power = PowerInfo.Get();
            _activity = _activityDetector.Detect();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Telemetry/pause evaluation failed: " + ex.Message);
            return;
        }
        UpdatePowerBindings();

        var decision = PerformancePolicy.EvaluatePause(Settings, _activity, _power);
        _pauseDecision = decision;

        var reasonChanged = _pauseReason != decision.Reason;
        var detailChanged = _pauseDetail != decision.Detail;
        if (reasonChanged)
        {
            _pauseReason = decision.Reason;
            OnPropertyChanged(nameof(PauseReason));
        }
        if (detailChanged)
        {
            _pauseDetail = decision.Detail;
            OnPropertyChanged(nameof(PauseDetail));
        }

        SetAutoPausedState(decision.ShouldPause);
        if (_isAutoPaused && (reasonChanged || detailChanged))
        {
            OnPropertyChanged(nameof(PreviewStatusText));
        }
        var activityText = _activity.DetectionSummary + (_activity.IsValid ? $" · “{Truncate(_activity.WindowTitle, 46)}”" : string.Empty);
        if (ActivitySummary != activityText) ActivitySummary = activityText;
        if (DecisionSummary != decision.Reason) DecisionSummary = decision.Reason;

        _host.SetAutoPause(decision);

        if (_power.OnAc != _lastPolicyOnAc)
        {
            ApplyPerformancePolicy();
        }
    }

    private static string Truncate(string text, int max) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Length <= max ? text : text[..(max - 1)] + "…";

    private string _activitySummary = "No foreground application detected";
    public string ActivitySummary { get => _activitySummary; private set => Set(ref _activitySummary, value); }

    private string _decisionSummary = "No auto-pause";
    public string DecisionSummary { get => _decisionSummary; private set => Set(ref _decisionSummary, value); }

    public string PowerText { get => _powerText; private set => Set(ref _powerText, value); }
    public string PowerSummary => PowerText;
    public bool OnAcPower { get => _onAcPower; private set => Set(ref _onAcPower, value); }

    private void UpdatePowerBindings()
    {
        var text = _power.SourceText;
        if (PowerText != text) PowerText = text;
        if (OnAcPower != _power.OnAc) OnAcPower = _power.OnAc;
    }

    public string ActivePresetName { get => _activePresetName; private set => Set(ref _activePresetName, value); }
    public string ActivePresetShort { get => _activePresetShort; private set => Set(ref _activePresetShort, value); }
    public string ActivePresetDescription { get => _activePresetDescription; private set => Set(ref _activePresetDescription, value); }
    public string ActivePresetGlyph { get => _activePresetGlyph; private set => Set(ref _activePresetGlyph, value); }
    public Brush ActivePresetAccent { get => _activePresetAccent; private set => Set(ref _activePresetAccent, value); }
    public string TelemetryCadenceText { get => _telemetryCadenceText; private set => Set(ref _telemetryCadenceText, value); }
    public string BehaviorSummary { get => _behaviorSummary; private set => Set(ref _behaviorSummary, value); }

    private string _performanceNote = string.Empty;
    public string PerformanceNote { get => _performanceNote; private set => Set(ref _performanceNote, value); }

    private void ApplyPerformancePolicy()
    {
        var preset = Settings.PerformancePreset;
        var interval = PerformancePolicy.TelemetryIntervalMs(preset, _power);
        _monitor.SetInterval(interval);

        foreach (var option in Presets) option.IsSelected = option.Preset == preset;
        var active = Presets.FirstOrDefault(p => p.Preset == preset) ?? Presets[0];

        ActivePresetName = PerformancePolicy.DisplayName(preset);
        ActivePresetShort = PerformancePolicy.ShortDescription(preset);
        ActivePresetDescription = PerformancePolicy.LongDescription(preset);
        ActivePresetGlyph = active.Glyph;
        ActivePresetAccent = active.AccentBrush;

        var powerLabel = preset == PerformancePreset.Automatic
            ? (_power.OnAc ? "on AC power" : "on battery")
            : _power.OnAc ? "AC power" : "battery power";
        TelemetryCadenceText = $"Telemetry every {FormatInterval(interval)} · {powerLabel}";
        BehaviorSummary = PerformancePolicy.BehaviorSummary(Settings);
        PerformanceNote = $"Live policy: system monitor samples every {FormatInterval(interval)}; wallpaper playback follows your auto-pause rules. FPS is not estimated or claimed.";
        TelemetryUpdatedText = _monitor.HasSample
            ? $"Last sample {DateTime.Now:HH:mm:ss} · every {FormatInterval(interval)}"
            : "Waiting for first sample…";
        _lastPolicyOnAc = _power.OnAc;
        OnPropertyChanged(nameof(PowerSummary));
    }

    private static string FormatInterval(int milliseconds) => $"{milliseconds / 1000.0:0.#} s";

    private void SelectPreset(object? parameter)
    {
        PerformancePreset? preset = parameter switch
        {
            PresetOption option => option.Preset,
            PerformancePreset value => value,
            string text when Enum.TryParse<PerformancePreset>(text, true, out var parsed) => parsed,
            _ => null
        };
        if (preset is null) return;
        if (Settings.PerformancePreset == preset.Value)
        {
            ApplyPerformancePolicy();
            return;
        }
        Settings.PerformancePreset = preset.Value;
        ShowToast($"Performance preset set to {PerformancePolicy.DisplayName(preset.Value)}.");
    }

    // ---------------------------------------------------------------- telemetry
    public double CpuPercent { get => _cpuPercent; private set { if (Set(ref _cpuPercent, value)) OnPropertyChanged(nameof(CpuGaugeValue)); } }
    public double RamPercent { get => _ramPercent; private set { if (Set(ref _ramPercent, value)) OnPropertyChanged(nameof(RamGaugeValue)); } }
    public double CpuGaugeValue => Math.Clamp(_cpuPercent, 0, 100);
    public double RamGaugeValue => Math.Clamp(_ramPercent, 0, 100);
    public string CpuValueText { get => _cpuValueText; private set => Set(ref _cpuValueText, value); }
    public string RamValueText { get => _ramValueText; private set => Set(ref _ramValueText, value); }
    public string RamPercentText { get => _ramPercentText; private set => Set(ref _ramPercentText, value); }
    public string DownloadText { get => _downloadText; private set => Set(ref _downloadText, value); }
    public string UploadText { get => _uploadText; private set => Set(ref _uploadText, value); }
    public string TelemetryUpdatedText { get => _telemetryUpdatedText; private set => Set(ref _telemetryUpdatedText, value); }
    public IReadOnlyList<double> CpuHistory { get => _cpuHistory; private set => Set(ref _cpuHistory, value); }
    public IReadOnlyList<double> RamHistory { get => _ramHistory; private set => Set(ref _ramHistory, value); }

    private void OnMetricsUpdated(SystemMetrics metrics)
    {
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_shutdown) return;
            _cpuSamples.Add(Math.Clamp(metrics.CpuPercent, 0, 100));
            if (_cpuSamples.Count > HistoryLength) _cpuSamples.RemoveAt(0);
            _ramSamples.Add(Math.Clamp(metrics.RamPercent, 0, 100));
            if (_ramSamples.Count > HistoryLength) _ramSamples.RemoveAt(0);

            CpuPercent = metrics.CpuPercent;
            RamPercent = metrics.RamPercent;
            CpuValueText = metrics.CpuValueText;
            RamValueText = metrics.RamValueText;
            RamPercentText = metrics.RamPercentText;
            DownloadText = metrics.DownloadText;
            UploadText = metrics.UploadText;
            CpuHistory = _cpuSamples.ToArray();
            RamHistory = _ramSamples.ToArray();
            TelemetryUpdatedText = $"Last sample {metrics.Timestamp:HH:mm:ss} · every {FormatInterval(_monitor.IntervalMs)}";
        }));
    }

    // ---------------------------------------------------------------- settings side effects
    public string VolumePercentText => $"{Math.Round(Settings.Volume * 100):0}%";
    public string DataFolderPath => AppPaths.DataRoot;
    public string SettingsFileText => $"Saved automatically to {AppPaths.SettingsFile}";
    public string FavoritesCountText => $"{Settings.Favorites.Count} favorite{(Settings.Favorites.Count == 1 ? string.Empty : "s")}";
    public Brush ToastAccentBrush => _toastIsError ? DangerBrush : CyanBrush;
    public string ToastGlyph => _toastIsError ? "\uE783" : "\uE946";

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_shutdown) return;
        switch (e.PropertyName)
        {
            case nameof(AppSettings.Volume):
            case nameof(AppSettings.IsMuted):
            case nameof(AppSettings.Loop):
                OnPropertyChanged(nameof(VolumePercentText));
                _host.SetPlaybackSettings(Settings.Volume, Settings.IsMuted, Settings.Loop);
                ScheduleSave();
                break;

            case nameof(AppSettings.PerformancePreset):
                ApplyPerformancePolicy();
                ScheduleSave();
                break;

            case nameof(AppSettings.PauseOnFullscreenApps):
            case nameof(AppSettings.PauseOnGames):
            case nameof(AppSettings.PauseOnMaximizedWindows):
            case nameof(AppSettings.PauseOnBattery):
                BehaviorSummary = PerformancePolicy.BehaviorSummary(Settings);
                RunPauseEvaluation();
                ScheduleSave();
                break;

            case nameof(AppSettings.StartWithWindows):
                if (_suppressSettingSideEffects) break;
                if (!StartupService.SetEnabled(Settings.StartWithWindows, out var error))
                {
                    _suppressSettingSideEffects = true;
                    Settings.StartWithWindows = StartupService.IsEnabled();
                    _suppressSettingSideEffects = false;
                    ShowToast("Couldn't update “Start with Windows”. " + error, true);
                }
                else
                {
                    ScheduleSave();
                    ShowToast(Settings.StartWithWindows ? "Z8Wall will start with Windows." : "Z8Wall won't start with Windows.");
                }
                break;

            case nameof(AppSettings.MonitorPreference):
                _host.UpdateMonitorPreference(Settings.MonitorPreference);
                OnPropertyChanged(nameof(MonitorSummary));
                ScheduleSave();
                break;

            case nameof(AppSettings.SelectedCategory):
                SyncFilterFromSettings();
                ScheduleSave();
                break;

            case nameof(AppSettings.SelectedWallpaperId):
            case nameof(AppSettings.LastAppliedWallpaperId):
            case nameof(AppSettings.AutoRestoreLastWallpaper):
            case nameof(AppSettings.StartMinimized):
            case nameof(AppSettings.RetryRestoreOnFailure):
            case nameof(AppSettings.ShowSystemMonitor):
                ScheduleSave();
                break;
        }
    }

    public bool ToastVisible { get => _toastVisible; private set => Set(ref _toastVisible, value); }
    public string ToastMessage { get => _toastMessage; private set => Set(ref _toastMessage, value); }
    public bool ToastIsError
    {
        get => _toastIsError;
        private set
        {
            if (!Set(ref _toastIsError, value)) return;
            OnPropertyChanged(nameof(ToastAccentBrush));
            OnPropertyChanged(nameof(ToastGlyph));
        }
    }

    public void ShowToast(string message, bool error = false)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(new Action(() => ShowToast(message, error)));
            return;
        }
        ToastMessage = message;
        ToastIsError = error;
        ToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void ScheduleSave()
    {
        if (_shutdown) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    // ---------------------------------------------------------------- settings actions
    private void OpenInExplorer(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not open folder: " + path, ex);
            ShowToast("Couldn't open the folder: " + ex.Message, true);
        }
    }

    private void OpenLogFile()
    {
        try
        {
            if (!File.Exists(AppLog.LogFile))
            {
                ShowToast("No log file has been written yet.");
                return;
            }
            Process.Start(new ProcessStartInfo(AppLog.LogFile) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not open log file.", ex);
            ShowToast("Couldn't open the log file: " + ex.Message, true);
        }
    }

    private void OpenUserGuide()
    {
        try
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "README.md"),
                Path.Combine(AppContext.BaseDirectory, "docs", "UserGuide.md"),
                Path.Combine(AppContext.BaseDirectory, "docs", "UserGuide.html")
            };
            var found = candidates.FirstOrDefault(File.Exists);
            if (found is null)
            {
                ShowToast("The README isn't next to the app in this build. Open the project folder's README.md.");
                return;
            }
            Process.Start(new ProcessStartInfo(found) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not open the user guide.", ex);
            ShowToast("Couldn't open the user guide: " + ex.Message, true);
        }
    }

    private void ResetSettings()
    {
        var owner = Application.Current.MainWindow;
        var confirm = MessageBox.Show(
            owner,
            "Reset all Z8Wall settings to their defaults?\n\nPlayback volume, performance preset, background behavior, startup preference, category filter and favorites will be reset. Your wallpaper files are not deleted.",
            "Reset settings",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        _suppressSettingSideEffects = true;
        Settings.Volume = 0.65;
        Settings.IsMuted = false;
        Settings.Loop = true;
        Settings.PerformancePreset = PerformancePreset.Automatic;
        Settings.PauseOnFullscreenApps = true;
        Settings.PauseOnGames = true;
        Settings.PauseOnMaximizedWindows = false;
        Settings.PauseOnBattery = false;
        Settings.AutoRestoreLastWallpaper = true;
        Settings.StartMinimized = true;
        Settings.RetryRestoreOnFailure = true;
        Settings.ShowSystemMonitor = true;
        Settings.MonitorPreference = "All";
        Settings.SelectedCategory = CategoryCatalog.All;
        Settings.Favorites.Clear();
        foreach (var item in AllWallpapers) item.IsFavorite = false;
        _suppressSettingSideEffects = false;

        // Apply side effects that were intentionally suppressed while resetting.
        if (Settings.StartWithWindows)
        {
            Settings.StartWithWindows = false;
        }
        else if (StartupService.IsEnabled())
        {
            StartupService.SetEnabled(false, out _);
        }
        Settings.RaiseFavoritesChanged();
        SearchText = string.Empty;
        foreach (var item in AllWallpapers) item.IsFavorite = false;
        SyncFilterFromSettings();
        RebuildMyWallpapers();
        ApplyPerformancePolicy();
        _host.SetPlaybackSettings(Settings.Volume, Settings.IsMuted, Settings.Loop);
        _host.UpdateMonitorPreference(Settings.MonitorPreference);
        RunPauseEvaluation();
        _settingsService.Save();
        OnPropertyChanged(nameof(VolumePercentText));
        OnPropertyChanged(nameof(FavoritesCountText));
        ShowToast("Settings reset to defaults.");
    }

    // ---------------------------------------------------------------- shutdown
    public void Shutdown()
    {
        if (_shutdown) return;
        _shutdown = true;
        AppLog.Info("Z8Wall shutting down.");
        try
        {
            _pauseTimer.Stop();
            _saveTimer.Stop();
            _toastTimer.Stop();
            _restorePending = false;
            _restoreCandidate = null;
        }
        catch
        {
        }
        try
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnSystemDisplaySettingsChanged;
        }
        catch
        {
        }
        _library.LibraryChangedExternally -= OnLibraryChangedExternally;
        _monitor.MetricsUpdated -= OnMetricsUpdated;
        _host.StatusChanged -= OnHostStatusChanged;
        _host.MonitorPreferenceCorrected -= OnMonitorPreferenceCorrected;
        Settings.PropertyChanged -= OnSettingChanged;

        _monitor.Dispose();
        _host.Dispose();
        _library.Dispose();
        _settingsService.Save();
    }

    public void Dispose() => Shutdown();

    // ---------------------------------------------------------------- INotifyPropertyChanged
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
