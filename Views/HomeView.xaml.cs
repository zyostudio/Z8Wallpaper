using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Z8Wall.Models;
using Z8Wall.Services;
using Z8Wall.ViewModels;

namespace Z8Wall.Views;

public partial class HomeView : UserControl
{
    private MainViewModel? _vm;
    private string? _loadedPath;

    public HomeView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => Attach(e.NewValue as MainViewModel);
        Loaded += (_, _) =>
        {
            if (_vm is null) Attach(DataContext as MainViewModel);
            else EnsureLoaded();
            InfoScroller.ScrollToTop();
            // WPF focuses the first focusable control after the window activates, which can
            // scroll the info card. Put it back to the top once focus has settled.
            Dispatcher.BeginInvoke(new Action(() => InfoScroller.ScrollToTop()), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        };
    }

    private void Attach(MainViewModel? vm)
    {
        if (ReferenceEquals(_vm, vm)) return;

        if (_vm is not null)
        {
            _vm.PreviewLoadRequested -= OnPreviewLoadRequested;
            _vm.PreviewUnloadRequested -= OnPreviewUnloadRequested;
            _vm.PreviewRestartRequested -= OnPreviewRestartRequested;
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _vm = vm;

        if (_vm is not null)
        {
            _vm.PreviewLoadRequested += OnPreviewLoadRequested;
            _vm.PreviewUnloadRequested += OnPreviewUnloadRequested;
            _vm.PreviewRestartRequested += OnPreviewRestartRequested;
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            EnsureLoaded();
        }
    }

    private void EnsureLoaded()
    {
        if (_vm?.CurrentWallpaper is not { } item) return;
        if (_loadedPath is not null && string.Equals(_loadedPath, item.FilePath, StringComparison.OrdinalIgnoreCase) && PreviewPlayer.Source is not null)
        {
            return;
        }
        LoadItem(item);
    }

    private void OnPreviewLoadRequested(WallpaperItem item) => LoadItem(item);

    private void LoadItem(WallpaperItem item)
    {
        try
        {
            _loadedPath = item.FilePath;
            PreviewPlayer.Stop();
            PreviewPlayer.Source = new Uri(item.FilePath, UriKind.Absolute);
            if (_vm?.ShouldPreviewPlay == true) PreviewPlayer.Play();
        }
        catch (Exception ex)
        {
            _vm?.ReportPreviewFailure(ex.Message);
        }
    }

    private void OnPreviewUnloadRequested()
    {
        try
        {
            _loadedPath = null;
            PreviewPlayer.Stop();
            PreviewPlayer.Source = null;
        }
        catch
        {
            // Ignore player teardown errors.
        }
    }

    private void OnPreviewRestartRequested()
    {
        try
        {
            PreviewPlayer.Position = TimeSpan.Zero;
            if (_vm?.ShouldPreviewPlay == true) PreviewPlayer.Play();
        }
        catch
        {
            // The player may not be ready yet; MediaOpened will start playback.
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;
        if (e.PropertyName is nameof(MainViewModel.CurrentWallpaper))
        {
            // Scroll the info card back to the top whenever a different wallpaper is selected.
            Dispatcher.BeginInvoke(new Action(() => InfoScroller.ScrollToTop()), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        if (e.PropertyName is not (nameof(MainViewModel.ShouldPreviewPlay) or nameof(MainViewModel.HasPreviewError)))
        {
            return;
        }

        // Only drive the player once the loaded source matches the selected wallpaper.
        if (_vm.CurrentWallpaper is not { } current) return;
        if (!string.Equals(current.FilePath, _loadedPath, StringComparison.OrdinalIgnoreCase)) return;
        if (_vm.HasPreviewError || PreviewPlayer.Source is null) return;

        try
        {
            if (_vm.ShouldPreviewPlay) PreviewPlayer.Play();
            else PreviewPlayer.Pause();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Preview play state change failed: " + ex.Message);
        }
    }

    private void PreviewPlayer_MediaOpened(object sender, RoutedEventArgs e)
    {
        _vm?.ReportPreviewOpened();
        try
        {
            if (_vm?.ShouldPreviewPlay == true) PreviewPlayer.Play();
            else PreviewPlayer.Pause();
        }
        catch
        {
            // Playback errors are surfaced through MediaFailed.
        }
    }

    private void PreviewPlayer_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        try
        {
            if (_vm.Settings.Loop)
            {
                PreviewPlayer.Position = TimeSpan.Zero;
                if (_vm.ShouldPreviewPlay) PreviewPlayer.Play();
            }
            else
            {
                _vm.NotifyPreviewEnded();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Preview loop restart failed: " + ex.Message);
        }
    }

    private void PreviewPlayer_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        try
        {
            PreviewPlayer.Stop();
        }
        catch
        {
            // Ignore; the failure is reported below.
        }
        _vm?.ReportPreviewFailure(e.ErrorException?.Message);
    }
}
