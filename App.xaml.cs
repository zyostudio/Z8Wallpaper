using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using Z8Wall.Services;
using Z8Wall.ViewModels;

namespace Z8Wall;

public partial class App : Application
{
    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private Forms.NotifyIcon? _trayIcon;
    private bool _trayHintShown;
    private bool _exiting;
    private int _handlingUiError;

    internal bool IsExiting => _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        SessionEnding += OnSessionEnding;

        AppPaths.EnsureCreated();
        AppLog.Info("=== Z8Wall session started ===");

        try
        {
            _viewModel = new MainViewModel();
            var window = new MainWindow { DataContext = _viewModel };
            _mainWindow = window;
            MainWindow = window;
            window.Show();
            SetupTrayIcon();
            await _viewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Startup failed.", ex);
            MessageBox.Show(
                "Z8Wall could not start.\n\n" + ex.Message + "\n\nDetails were written to:\n" + AppLog.LogFile,
                "Z8Wall",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _viewModel?.Shutdown();
        }
        catch (Exception ex)
        {
            AppLog.Error("Shutdown error.", ex);
        }
        DisposeTrayIcon();
        AppLog.Info("=== Z8Wall session ended ===");
        base.OnExit(e);
    }

    // ---------------------------------------------------------------- system tray
    private void SetupTrayIcon()
    {
        try
        {
            var menu = new Forms.ContextMenuStrip();
            var openItem = new Forms.ToolStripMenuItem("Open Z8Wall");
            openItem.Font = new Drawing.Font(openItem.Font, Drawing.FontStyle.Bold);
            openItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(ShowMainWindow));
            var exitItem = new Forms.ToolStripMenuItem("Exit Z8Wall");
            exitItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(ExitFromTray));
            menu.Items.Add(openItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new Forms.NotifyIcon
            {
                Icon = LoadTrayIcon(),
                Text = "Z8Wall - Live Wallpaper",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(ShowMainWindow));
            _trayIcon.BalloonTipTitle = "Z8Wall is still running";
            _trayIcon.BalloonTipText = "Your live wallpaper keeps playing. Open Z8Wall from this tray icon, or right-click and choose Exit Z8Wall to quit.";
            _trayIcon.BalloonTipIcon = Forms.ToolTipIcon.Info;
        }
        catch (Exception ex)
        {
            AppLog.Warn("System tray icon unavailable: " + ex.Message);
        }
    }

    private static Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var exe = Environment.ProcessPath ?? AppPaths.ExecutablePath;
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
            {
                var icon = Drawing.Icon.ExtractAssociatedIcon(exe);
                if (icon is not null) return icon;
            }
        }
        catch
        {
            // Fall through to the stock icon.
        }
        return Drawing.SystemIcons.Application;
    }

    private void DisposeTrayIcon()
    {
        var tray = _trayIcon;
        _trayIcon = null;
        if (tray is null) return;
        try
        {
            tray.Visible = false;
            tray.Dispose();
        }
        catch
        {
        }
    }

    internal void NotifyHiddenToTray()
    {
        if (_trayIcon is null || _trayHintShown) return;
        _trayHintShown = true;
        try
        {
            _trayIcon.ShowBalloonTip(3500);
        }
        catch
        {
        }
    }

    private void ShowMainWindow()
    {
        var window = _mainWindow;
        if (window is null || _exiting) return;
        try
        {
            if (!window.IsVisible) window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            window.Topmost = true;
            window.Topmost = false;
            window.Focus();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not restore the main window: " + ex.Message);
        }
    }

    private void ExitFromTray()
    {
        if (_exiting) return;
        ExitApplication("Exit requested from the system tray.");
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        _exiting = true;
        CloseMainWindowForExit(forceShutdown: false);
    }

    internal void ExitApplication(string reason)
    {
        if (_exiting) return;
        _exiting = true;
        AppLog.Info(reason);
        CloseMainWindowForExit(forceShutdown: true);
    }

    private void CloseMainWindowForExit(bool forceShutdown)
    {
        try
        {
            _viewModel?.Shutdown();
        }
        catch (Exception ex)
        {
            AppLog.Error("Shutdown before exit failed.", ex);
        }
        DisposeTrayIcon();

        var window = _mainWindow;
        if (window is not null)
        {
            try
            {
                window.CloseForExit();
                return;
            }
            catch (Exception ex)
            {
                AppLog.Error("Could not close the main window for exit.", ex);
            }
        }

        if (forceShutdown)
        {
            try
            {
                Shutdown(0);
            }
            catch
            {
            }
        }
    }

    // ---------------------------------------------------------------- error handling
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("Unhandled UI exception.", e.Exception);
        e.Handled = true;
        if (Interlocked.Exchange(ref _handlingUiError, 1) == 1) return;
        try
        {
            MessageBox.Show(
                "Something went wrong, but Z8Wall kept running.\n\n" + e.Exception.Message +
                "\n\nDetails were written to:\n" + AppLog.LogFile,
                "Z8Wall",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            Interlocked.Exchange(ref _handlingUiError, 0);
        }
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        AppLog.Error("Unhandled application exception.", e.ExceptionObject as Exception);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLog.Warn("Unobserved background task exception: " + e.Exception.GetBaseException().Message);
        e.SetObserved();
    }
}
