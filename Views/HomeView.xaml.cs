using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Z8Wall.Models;
using Z8Wall.Services;
using Z8Wall.ViewModels;

namespace Z8Wall.Views;

public partial class HomeView : UserControl
{
    private MainViewModel? _vm;
    private string? _loadedPath;
    private bool _unloading;

    public HomeView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => Attach(e.NewValue as MainViewModel);
        Loaded += (_, _) =>
        {
            if (_vm is null) Attach(DataContext as MainViewModel);
            SyncPreview();
            InfoScroller.ScrollToTop();
            // WPF focuses the first focusable control after the window activates, which can
            // scroll the info card. Put it back to the top once focus has settled.
            Dispatcher.BeginInvoke(new Action(() => InfoScroller.ScrollToTop()), DispatcherPriority.ApplicationIdle);
        };
        Unloaded += (_, _) => UnloadPreview();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) SyncPreview();
            else UnloadPreview();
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
            SyncPreview();
        }
        else
        {
            UnloadPreview();
        }
    }

    private void SyncPreview()
    {
        if (_vm is null)
        {
            UnloadPreview();
            return;
        }

        if (!IsLoaded || !IsVisible || !_vm.ShouldPreviewStayLoaded ||
            _vm.CurrentWallpaper is not { } item || _vm.HasPreviewError)
        {
            UnloadPreview();
            return;
        }

        if (_loadedPath is null ||
            !string.Equals(_loadedPath, item.FilePath, StringComparison.OrdinalIgnoreCase) ||
            PreviewPlayer.Source is null)
        {
            LoadItem(item);
            return;
        }

        SyncPlayState();
    }

    private void SyncPlayState()
    {
        if (_vm is null || _loadedPath is null) return;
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

    private void OnPreviewLoadRequested(WallpaperItem item)
    {
        if (_vm is null || !IsLoaded || !IsVisible || !_vm.ShouldPreviewStayLoaded) return;
        if (_vm.HasPreviewError) return;
        LoadItem(item);
    }

    private void LoadItem(WallpaperItem item)
    {
        if (_vm is null || _vm.HasPreviewError) return;
        if (string.Equals(_loadedPath, item.FilePath, StringComparison.OrdinalIgnoreCase) &&
            PreviewPlayer.Source is not null)
        {
            SyncPlayState();
            return;
        }

        try
        {
            _unloading = true;
            try
            {
                PreviewPlayer.Stop();
                PreviewPlayer.Close();
                PreviewPlayer.Source = null;
            }
            finally
            {
                _unloading = false;
            }

            _loadedPath = item.FilePath;
            PreviewPlayer.Source = new Uri(item.FilePath, UriKind.Absolute);
            if (_vm.ShouldPreviewPlay) PreviewPlayer.Play();
        }
        catch (Exception ex)
        {
            UnloadPreview();
            _vm?.ReportPreviewFailure(ex.Message);
        }
    }

    private void OnPreviewUnloadRequested() => UnloadPreview();

    private void UnloadPreview()
    {
        _loadedPath = null;
        if (_unloading) return;
        _unloading = true;
        try
        {
            PreviewPlayer.Stop();
            PreviewPlayer.Close();
            PreviewPlayer.Source = null;
        }
        catch
        {
            // Ignore player teardown errors.
        }
        finally
        {
            _unloading = false;
        }
    }

    private void OnPreviewRestartRequested()
    {
        if (_vm is null) return;
        if (_loadedPath is null || PreviewPlayer.Source is null)
        {
            if (_vm.CurrentWallpaper is { } item) LoadItem(item);
            return;
        }
        try
        {
            PreviewPlayer.Position = TimeSpan.Zero;
            if (_vm.ShouldPreviewPlay) PreviewPlayer.Play();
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
            Dispatcher.BeginInvoke(new Action(() => InfoScroller.ScrollToTop()), DispatcherPriority.Loaded);
            SyncPreview();
            return;
        }
        if (e.PropertyName is nameof(MainViewModel.ShouldPreviewStayLoaded) or nameof(MainViewModel.ShouldPreviewPlay) or nameof(MainViewModel.HasPreviewError))
        {
            SyncPreview();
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
        if (_unloading) return;
        var detail = e.ErrorException?.Message;
        UnloadPreview();
        _vm?.ReportPreviewFailure(detail);
    }
}
