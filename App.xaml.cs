using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Z8Wall.Services;
using Z8Wall.ViewModels;

namespace Z8Wall;

/// <summary>
/// Windows startup management (Run key + Scheduled Tasks),
/// adapted from M7Wallpaper's desktop.rs for Z8Wall's HKCU Run integration.
/// </summary>
public static class StartupManager
{
    // Names matching the Z8Wall executable basename, so they don't conflict with other apps.
    private const string RUN_KEY = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string APP_NAME = "Z8Wall";
    private const string LEGACY_APP_NAME = "Z8Wall_legacy";

    /// <summary>
    /// Check whether a scheduled task for auto-start exists.
    /// </summary>
    public static bool StartupEnabled()
    {
        // SCHTASKS \Query \TN Z8Wall returns success → task exists.
        try
        {
            var psi = new ProcessStartInfo("schtasks", "/Query /TN Z8Wall")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Check whether the HKCU\Run value exists for Z8Wall.
    /// </summary>
    public static bool HasRunStartupValue()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RUN_KEY);
            if (key == null) return false;
            return key.GetValue(APP_NAME) != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Remove a Run value (safe if already absent).
    /// </summary>
    public static void DeleteStartupValue()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RUN_KEY, writable: true);
            if (key != null) key.DeleteValue(APP_NAME, false);
        }
        catch { }
    }

    /// <summary>
    /// Add the Z8Wall executable to HKCU\Run (with --startup argument).
    /// </summary>
    public static void SetStartupValue(string exePath)
    {
        try
        {
            // Quote the path so arguments are preserved on launch.
            string quoted = "\"" + exePath + "\"";
            using var key = Registry.CurrentUser.CreateSubKey(RUN_KEY);
            if (key != null) key.SetValue(APP_NAME, quoted, RegistryValueKind.String);
        }
        catch { }
    }

    /// <summary>
    /// Register a Windows Scheduled Task that runs at logon (fallback if HKCU\Run fails).
    /// </summary>
    public static void RegisterScheduledTask(string exePath)
    {
        try
        {
            // Sanitize the executable path for XML.
            string safeExe = exePath
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("'", "&apos;");

            string xml = $@"
<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers><LogonTrigger><UserId>S-1-5-18</UserId><Delay>PT5S</Delay></LogonTrigger></Triggers>
  <Principals><Principal id=""User""><UserId>S-1-5-18</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>7</Priority></Settings>
  <Actions Context=""User""><Exec><Command>{safeExe}</Command></Exec></Actions>
</Task>";

            // Write XML to a temp file and use schtasks /Create.
            string tmpPath = System.IO.Path.GetTempFileName();
            try
            {
                using var writer = new System.IO.StreamWriter(tmpPath, false, System.Text.Encoding.GetEncoding(1252));
                writer.Write(xml);
                writer.Flush();
                // Run: schtasks /Create /TN Z8Wall /XML "path" /F
                var psi = new ProcessStartInfo("schtasks", "/Create /TN Z8Wall /XML \"" + tmpPath + "\" /F")
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi);
                if (proc != null) proc.WaitForExit();
            }
            finally
            {
                try { System.IO.File.Delete(tmpPath); } catch { }
            }
        }
        catch { }
    }

    /// <summary>
    /// Primary entry: prefer Scheduled Task, fall back to HKCU\Run.
    /// Call this once at application start-up.
    /// </summary>
    public static void EnsureStartup(string exePath)
    {
        if (StartupEnabled())
        {
            // Task already exists – clean up legacy HKCU values.
            DeleteStartupValue();
            return;
        }

        // Try registering a scheduled task first.
        RegisterScheduledTask(exePath);

        // If that didn't take effect, write the HKCU\Run value.
        // (If the task was created in the same session it may not be visible yet,
        //  so also write the Run value as a best-effort.)
        SetStartupValue(exePath);
    }
}

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\ZyoStudio.Z8Wall.SingleInstance";
    private const string ActivateEventName = @"Local\ZyoStudio.Z8Wall.Activate";

    private const long WorkingSetBudgetBytes = 16L * 1024 * 1024;

    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private Forms.NotifyIcon? _trayIcon;
    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateEvent;
    private CancellationTokenSource? _activateListenerCts;
    private Process? _currentProcess;
    private System.Threading.Timer? _workingSetGuard;
    private bool _secondaryInstance;
    private bool _trayHintShown;
    private bool _exiting;
    private int _handlingUiError;

    internal bool IsExiting => _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (!TryAcquireSingleInstance())
        {
            _secondaryInstance = true;
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        SessionEnding += OnSessionEnding;

        AppPaths.EnsureCreated();
        AppLog.Info("=== Z8Wall session started ===");
        var launchedByStartup = e.Args.Any(a =>
            string.Equals(a, StartupService.StartupArgument, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        try
        {
            _viewModel = new MainViewModel();
            _viewModel.RestoreSettled += OnRestoreSettled;
            StartWorkingSetGuard();
            SetupTrayIcon();
            // Load the library and start the desktop restore without creating any window.
            // The UI is only built when the user opens Z8Wall (or at manual launch).
            await _viewModel.InitializeAsync();
            if (_exiting) return;

            if (launchedByStartup && _viewModel.Settings.StartMinimized)
            {
                AppLog.Info("Started in the system tray (window not created).");
                TrimWorkingSet();
            }
            else
            {
                ShowMainWindow();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Startup failed.", ex);
            MessageBox.Show(
                "Z8Wall could not start.\n\n" + ex.Message + "\n\nDetails were written to:\n" + AppLog.LogFile,
                "Z8Wall",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            _exiting = true;
            Shutdown(-1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_secondaryInstance)
        {
            base.OnExit(e);
            return;
        }
        StopWorkingSetGuard();
        try
        {
            _activateListenerCts?.Cancel();
            _activateEvent?.Set();
        }
        catch
        {
        }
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
        ReleaseSingleInstance();
        base.OnExit(e);
    }

    // ---------------------------------------------------------------- single instance
    private bool TryAcquireSingleInstance()
    {
        try
        {
            _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
            if (!createdNew)
            {
                // Another Z8Wall is already running (tray or window): ask it to show, then exit.
                _instanceMutex.Dispose();
                _instanceMutex = null;
                try
                {
                    using var signal = EventWaitHandle.OpenExisting(ActivateEventName);
                    signal.Set();
                }
                catch
                {
                    // The primary instance may still be starting; nothing else to do.
                }
                return false;
            }

            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            _activateListenerCts = new CancellationTokenSource();
            var token = _activateListenerCts.Token;
            var dispatcher = Dispatcher;
            var activateEvent = _activateEvent;
            _ = Task.Run(() =>
            {
                var handles = new WaitHandle[] { activateEvent, token.WaitHandle };
                while (!token.IsCancellationRequested)
                {
                    int signaled;
                    try
                    {
                        signaled = WaitHandle.WaitAny(handles);
                    }
                    catch
                    {
                        break;
                    }
                    if (signaled != 0) break;
                    try
                    {
                        dispatcher.BeginInvoke(new Action(ShowMainWindow));
                    }
                    catch
                    {
                        break;
                    }
                }
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Single-instance guard unavailable: " + ex.Message);
            return true;
        }
    }

    private void ReleaseSingleInstance()
    {
        try
        {
            _activateEvent?.Dispose();
        }
        catch
        {
        }
        _activateEvent = null;
        try
        {
            _activateListenerCts?.Dispose();
        }
        catch
        {
        }
        _activateListenerCts = null;
        if (_instanceMutex is not null)
        {
            try
            {
                _instanceMutex.ReleaseMutex();
            }
            catch
            {
            }
            try
            {
                _instanceMutex.Dispose();
            }
            catch
            {
            }
            _instanceMutex = null;
        }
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
        if (_viewModel is null || _exiting) return;
        try
        {
            var window = _mainWindow;
            if (window is null)
            {
                // Build the WPF UI only on demand so tray/startup mode stays light.
                _viewModel.SetUiActive(true);
                window = new MainWindow { DataContext = _viewModel };
                _mainWindow = window;
                MainWindow = window;
                window.Show();
            }
            else
            {
                if (!window.IsVisible) window.Show();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                _viewModel.SetUiActive(true);
            }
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

    internal void OnMainWindowHidden(MainWindow window)
    {
        if (!ReferenceEquals(window, _mainWindow)) return;
        _viewModel?.SetUiActive(false);

        // Release the entire WPF window (views, bindings and the preview media
        // pipeline) once it is hidden; it is rebuilt on demand from the tray.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!ReferenceEquals(window, _mainWindow) || window.IsVisible) return;
            try
            {
                window.DataContext = null;
                window.CloseForExit();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Could not release the hidden window: " + ex.Message);
            }
            _mainWindow = null;
            MainWindow = null;
            _viewModel?.ReleaseUiResources();
            TrimWorkingSet();
        }));
    }

    internal void OnMainWindowStateChanged(WindowState state)
    {
        if (_mainWindow is null || _exiting) return;
        var active = _mainWindow.IsVisible && state != WindowState.Minimized;
        _viewModel?.SetUiActive(active);
        if (!active) _ = TrimWorkingSetDeferredAsync();
    }

    private async Task TrimWorkingSetDeferredAsync()
    {
        try
        {
            await Task.Delay(500);
            if (_exiting || (_mainWindow is not null && _mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)) return;
            TrimWorkingSet();
        }
        catch
        {
            // Memory trimming is best effort.
        }
    }

    /// <summary>
    /// Releases the working set once the restored desktop video has allocated its
    /// decoder buffers, so tray-only startup keeps a small resident footprint.
    /// </summary>
    private void OnRestoreSettled()
    {
        if (_exiting) return;
        _ = TrimAfterRestoreAsync();
    }

    private async Task TrimAfterRestoreAsync()
    {
        try
        {
            // Give Media Foundation a moment to finish creating its decoder surface pool.
            await Task.Delay(3500);
            if (_exiting || _viewModel is null || _viewModel.UiActive) return;
            var window = _mainWindow;
            if (window is not null && window.IsVisible && window.WindowState != WindowState.Minimized) return;
            TrimWorkingSet();
        }
        catch
        {
            // Memory trimming is best effort.
        }
    }

    /// <summary>
    /// Keeps the tray-only process near its 20 MB working-set budget. The guard only
    /// touches the working set (no GC pause) and never trims while the main window is
    /// open, so UI responsiveness and the desktop decoder are unaffected.
    /// </summary>
    private void StartWorkingSetGuard()
    {
        if (_workingSetGuard is not null) return;
        _workingSetGuard = new System.Threading.Timer(_ => MaintainWorkingSetBudget(), null,
            TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));
    }

    private void StopWorkingSetGuard()
    {
        try
        {
            _workingSetGuard?.Dispose();
        }
        catch
        {
            // Memory trimming is best effort.
        }
        _workingSetGuard = null;
    }

    private void MaintainWorkingSetBudget()
    {
        if (_exiting || _viewModel is { UiActive: true }) return;
        try
        {
            var process = _currentProcess ??= Process.GetCurrentProcess();
            if (process.WorkingSet64 <= WorkingSetBudgetBytes) return;
            EmptyWorkingSet(process.Handle);
        }
        catch
        {
            // Memory trimming is best effort.
        }
    }

    private static void TrimWorkingSet()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, blocking: true, compacting: false);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Optimized, blocking: true, compacting: false);
            EmptyWorkingSet(Process.GetCurrentProcess().Handle);
        }
        catch
        {
            // Memory trimming is best effort.
        }
    }

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    private void ExitFromTray()
    {
        if (_exiting) return;
        ExitApplication("Exit requested from the system tray.");
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        if (_exiting) return;
        _exiting = true;
        CleanupForExit();
        try { Shutdown(0); } catch { }
    }

    internal void ExitApplication(string reason)
    {
        if (_exiting) return;
        _exiting = true;
        AppLog.Info(reason);
        CleanupForExit();
        try { Shutdown(0); } catch { }
    }

    private void CleanupForExit()
    {
        StopWorkingSetGuard();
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
        _mainWindow = null;
        MainWindow = null;
        if (window is not null)
        {
            try
            {
                window.CloseForExit();
            }
            catch (Exception ex)
            {
                AppLog.Error("Could not close the main window for exit.", ex);
            }
        }
        TrimWorkingSet();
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
