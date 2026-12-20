using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Z8Wall.Models;

namespace Z8Wall.Services;

/// <summary>
/// Hosts the live wallpaper on the real Windows desktop (behind icons).
/// A native flip-model surface is parented into Explorer's desktop window and driven
/// by Media Foundation + DXGI (see <see cref="DxgiVideoSurface"/>). The host keeps it
/// directly below the desktop icon view across Explorer restarts and display changes.
/// </summary>
public sealed class DesktopWallpaperHost : IDisposable
{
    private sealed class SurfaceEntry
    {
        public SurfaceEntry(DxgiVideoSurface surface) => Surface = surface;
        public DxgiVideoSurface Surface { get; }
        public IntPtr ParentHandle { get; set; }
        public IntPtr AnchorHandle { get; set; }
    }

    private readonly Dispatcher _dispatcher;
    private readonly List<SurfaceEntry> _surfaces = new();
    private readonly DispatcherTimer _guardTimer;
    private readonly HwndSource? _messageSink;
    private readonly uint _taskbarCreatedMessage;
    private int _pendingTaskbarReattach;

    private WallpaperItem? _appliedItem;
    private string _preference = "All";
    private bool _loop = true;
    private bool _manualPaused;
    private bool _ended;
    private bool _lastDesiredPlaying;
    private PauseDecision _autoPause = new(false, "None", "No blocking foreground activity detected.");
    private DesktopHostStatus _status = DesktopHostStatus.Idle;
    private string _lastLayoutSignature = string.Empty;
    private bool _disposed;
    private bool _reentrancy;

    public event Action<DesktopHostStatus>? StatusChanged;

    /// <summary>Raised when restored monitor layout no longer matches the saved preference.</summary>
    public event Action? MonitorPreferenceCorrected;

    public DesktopHostStatus Status => _status;
    public bool IsApplied => _appliedItem is not null;
    public WallpaperItem? CurrentWallpaper => _appliedItem;
    public string EffectiveMonitorPreference => ResolvePreference(_preference, out _);

    public DesktopWallpaperHost()
    {
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        try
        {
            var parameters = new HwndSourceParameters("Z8WallHostMessageSink")
            {
                Width = 0,
                Height = 0,
                ParentWindow = NativeMethods.HWND_MESSAGE
            };
            _messageSink = new HwndSource(parameters);
            _messageSink.AddHook(WndProc);
            _taskbarCreatedMessage = NativeMethods.RegisterWindowMessageW("TaskbarCreated");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Host message sink unavailable: " + ex.Message);
        }

        _guardTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(3000)
        };
        _guardTimer.Tick += (_, _) => GuardTick();

        try
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Display change notifications unavailable: " + ex.Message);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMessage != 0 && msg == unchecked((int)_taskbarCreatedMessage))
        {
            // Explorer restarted: wait briefly for the new desktop windows, then reattach.
            Interlocked.Exchange(ref _pendingTaskbarReattach, 1);
            AppLog.Info("TaskbarCreated received (Explorer restarted).");
        }
        return IntPtr.Zero;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        try
        {
            _dispatcher.BeginInvoke(new Action(() => HandleDisplayChange("display settings changed")));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not process display change: " + ex.Message);
        }
    }

    private void HandleDisplayChange(string reason)
    {
        if (_disposed || _appliedItem is null) return;
        try
        {
            AppLog.Info("Desktop layout update: " + reason);
            var resolved = ResolvePreference(_preference, out var corrected);
            if (corrected && resolved != _preference)
            {
                _preference = resolved;
                MonitorPreferenceCorrected?.Invoke();
            }

            if (_surfaces.Count == 0 || !CheckParentAlive() || _surfaces.Any(e => e.Surface.IsFaulted))
            {
                Reattach(reason);
                return;
            }

            foreach (var entry in _surfaces)
            {
                PositionSurface(entry, entry.ParentHandle);
            }
            _lastLayoutSignature = LayoutSignature();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            AppLog.Error("Display change recovery failed.", ex);
        }
    }

    private static string LayoutSignature()
    {
        try
        {
            return string.Join("|", DisplayService.GetMonitors().Select(m => $"{m.DeviceName}:{m.Left},{m.Top},{m.Width},{m.Height}"));
        }
        catch
        {
            return string.Empty;
        }
    }

    private bool CheckParentAlive()
    {
        if (_surfaces.Count == 0) return false;
        foreach (var entry in _surfaces)
        {
            var hwnd = entry.Surface.Handle;
            if (!NativeMethods.IsWindow(hwnd)) return false;
            if (!NativeMethods.IsWindow(entry.ParentHandle)) return false;
            if (NativeMethods.GetParent(hwnd) != entry.ParentHandle) return false;
            if (entry.AnchorHandle != IntPtr.Zero &&
                (!NativeMethods.IsWindow(entry.AnchorHandle) || NativeMethods.GetParent(entry.AnchorHandle) != entry.ParentHandle))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsDirectlyBelowAnchor(SurfaceEntry entry)
    {
        if (entry.AnchorHandle == IntPtr.Zero) return true;
        return NativeMethods.GetWindow(entry.Surface.Handle, NativeMethods.GW_HWNDPREV) == entry.AnchorHandle;
    }

    private void GuardTick()
    {
        if (_disposed || _appliedItem is null || _reentrancy) return;
        _reentrancy = true;
        try
        {
            if (Interlocked.Exchange(ref _pendingTaskbarReattach, 0) == 1)
            {
                Reattach("Explorer restarted");
                return;
            }

            if (_appliedItem is not null && !File.Exists(_appliedItem.FilePath))
            {
                AppLog.Warn("Applied wallpaper file disappeared: " + _appliedItem.FilePath);
                CloseSurfaces();
                _appliedItem = null;
                _guardTimer.Stop();
                SetStatus(DesktopHostState.Error, "Wallpaper file is missing",
                    "The applied video was moved or deleted. Choose another wallpaper and apply it.", true);
                return;
            }

            var layout = LayoutSignature();
            if (!string.Equals(layout, _lastLayoutSignature, StringComparison.Ordinal))
            {
                HandleDisplayChange("display layout changed");
                return;
            }

            if (_surfaces.Count == 0)
            {
                Reattach("desktop host surface missing");
                return;
            }

            foreach (var entry in _surfaces.ToList())
            {
                if (!NativeMethods.IsWindow(entry.Surface.Handle))
                {
                    Reattach("desktop host window lost");
                    return;
                }
                if (entry.Surface.IsFaulted)
                {
                    AppLog.Warn("Desktop renderer faulted: " + (entry.Surface.FaultMessage ?? "unknown error"));
                    Reattach("desktop renderer stopped");
                    return;
                }
            }

            if (!CheckParentAlive())
            {
                Reattach("desktop host validation");
                return;
            }

            // On the raised desktop the static wallpaper is rendered by Explorer's
            // WorkerW child. If it vanished (Explorer restart, user toggles), bring it
            // back so it never paints over the live surface.
            var host = _surfaces[0].ParentHandle;
            if (DesktopSurfaceLocator.IsRaisedDesktop(host) &&
                !DesktopSurfaceLocator.EnsureWallpaperWorker(host))
            {
                AppLog.Warn("Explorer's raised-desktop WorkerW layer is missing; retrying.");
                Reattach("desktop wallpaper layer missing");
                return;
            }

            // Keep the render surface directly below the icon view; other wallpaper helpers
            // (for example Lively) can insert or raise their own Progman children.
            foreach (var entry in _surfaces)
            {
                var hwnd = entry.Surface.Handle;
                var needsStyleFix = !HasSurfaceStyles(hwnd);
                if (needsStyleFix) ApplyHostStyles(hwnd);
                if (needsStyleFix || !NativeMethods.IsWindowVisible(hwnd) || !IsDirectlyBelowAnchor(entry))
                {
                    PositionSurface(entry, entry.ParentHandle);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Desktop host guard failed.", ex);
        }
        finally
        {
            _reentrancy = false;
        }
    }

    private string ResolvePreference(string preference, out bool corrected)
    {
        corrected = false;
        var monitors = DisplayService.GetMonitors();
        if (string.IsNullOrWhiteSpace(preference) || string.Equals(preference, "All", StringComparison.OrdinalIgnoreCase))
            return "All";
        if (monitors.Any(m => string.Equals(m.DeviceName, preference, StringComparison.OrdinalIgnoreCase)))
            return preference;
        corrected = true;
        return "All";
    }

    private NativeMethods.RECT ComputeTargetRect()
    {
        var monitors = DisplayService.GetMonitors();
        MonitorInfo? target = null;
        if (!string.Equals(_preference, "All", StringComparison.OrdinalIgnoreCase))
        {
            target = monitors.FirstOrDefault(m => string.Equals(m.DeviceName, _preference, StringComparison.OrdinalIgnoreCase));
        }

        int left, top, right, bottom;
        if (target is not null)
        {
            left = target.Left;
            top = target.Top;
            right = target.Right;
            bottom = target.Bottom;
        }
        else
        {
            left = monitors.Min(m => m.Left);
            top = monitors.Min(m => m.Top);
            right = monitors.Max(m => m.Right);
            bottom = monitors.Max(m => m.Bottom);
        }

        return new NativeMethods.RECT
        {
            Left = left,
            Top = top,
            Right = Math.Max(right, left + 2),
            Bottom = Math.Max(bottom, top + 2)
        };
    }

    /// <summary>Loads a wallpaper onto the real desktop. Returns true when hosting is live.</summary>
    public bool Apply(WallpaperItem item, string monitorPreference)
    {
        if (_disposed) return false;
        CloseSurfaces();
        _appliedItem = null;

        if (!File.Exists(item.FilePath))
        {
            SetStatus(DesktopHostState.Error, "Wallpaper file is missing",
                $"\"{item.FilePath}\" no longer exists. Refresh the library or choose another wallpaper.", true);
            return false;
        }

        _preference = ResolvePreference(monitorPreference, out var corrected);
        if (corrected) MonitorPreferenceCorrected?.Invoke();
        _ended = false;
        _lastDesiredPlaying = false;

        var desktop = DesktopSurfaceLocator.Find(out var strategy);
        if (!desktop.IsValid)
        {
            SetStatus(DesktopHostState.Error, "Desktop surface unavailable",
                "Explorer's desktop window was not found. The preview still works; try Apply again after Explorer is ready.", true);
            return false;
        }

        DxgiVideoSurface? video = null;
        try
        {
            var target = ComputeTargetRect();
            var width = Math.Max(2, target.Right - target.Left);
            var height = Math.Max(2, target.Bottom - target.Top);
            video = new DxgiVideoSurface(item.FilePath, width, height, _loop,
                hwnd => AttachWindow(hwnd, desktop));
            video.Ended += () => OnSurfaceEnded(video);
            var entry = new SurfaceEntry(video)
            {
                ParentHandle = desktop.Parent,
                AnchorHandle = desktop.Anchor
            };
            _surfaces.Add(entry);

            _appliedItem = item;
            _lastLayoutSignature = LayoutSignature();
            SyncPlayback(force: true);
            video.Go();
            ShowWhenReady(video, entry);
            _guardTimer.Start();
            AppLog.Info($"Desktop host attached via {strategy} (parent=0x{desktop.Parent.ToInt64():X}, below icons) for '{item.Id}' on {EffectiveMonitorPreference}.");
            UpdateStatus();
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Desktop host apply failed.", ex);
            var failed = video;
            try { failed?.Dispose(); } catch { }
            if (failed is not null) _surfaces.RemoveAll(e => ReferenceEquals(e.Surface, failed));
            CloseSurfaces();
            _appliedItem = null;
            SetStatus(DesktopHostState.Error, "Couldn't start desktop wallpaper",
                "The desktop host could not be attached. The preview still works. Details: " + ex.Message, true);
            return false;
        }
    }

    public void Stop()
    {
        CloseSurfaces();
        _appliedItem = null;
        _ended = false;
        _guardTimer.Stop();
        _lastLayoutSignature = string.Empty;
        SetStatus(DesktopHostState.Idle, "No wallpaper applied", "Select a wallpaper and choose Apply Wallpaper.", true);
    }

    private void OnSurfaceEnded(DxgiVideoSurface surface)
    {
        if (_disposed) return;
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed || _appliedItem is null || _loop) return;
                if (!_surfaces.Any(e => ReferenceEquals(e.Surface, surface))) return;
                _ended = true;
                _lastDesiredPlaying = false;
                UpdateStatus();
            }));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not process desktop end-of-video event: " + ex.Message);
        }
    }

    private static bool HasSurfaceStyles(IntPtr hwnd)
    {
        var style = (long)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
        var exStyle = (long)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        return (style & NativeMethods.WS_CHILD) != 0 &&
               (exStyle & NativeMethods.WS_EX_NOREDIRECTIONBITMAP) != 0 &&
               (exStyle & NativeMethods.WS_EX_LAYERED) == 0;
    }

    private static void EnsureWorkerWAtBottom(IntPtr parent)
    {
        // Keep Explorer's static wallpaper WorkerW as the bottom-most child so it cannot
        // cover the live host if another app reorders Progman's children.
        var worker = IntPtr.Zero;
        NativeMethods.EnumChildWindows(parent, (h, _) =>
        {
            if (!string.Equals(GetWindowClassName(h), "WorkerW", StringComparison.Ordinal)) return true;
            worker = h;
            return false;
        }, IntPtr.Zero);
        if (worker == IntPtr.Zero) return;

        var last = IntPtr.Zero;
        for (var child = NativeMethods.GetWindow(parent, NativeMethods.GW_CHILD); child != IntPtr.Zero;
             child = NativeMethods.GetWindow(child, NativeMethods.GW_HWNDNEXT))
        {
            last = child;
        }
        if (last != worker)
        {
            NativeMethods.SetWindowPos(worker, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        NativeMethods.GetClassNameW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static void ApplyHostStyles(IntPtr hwnd)
    {
        // Must be applied before SetParent. Windows 11 24H2+ raised desktop (Progman with
        // WS_EX_NOREDIRECTIONBITMAP) only composites non-redirected DXGI swap chain
        // children: a WS_EX_LAYERED surface is painted over by Explorer's static wallpaper.
        // Keep the window hidden here; it is shown after the first frame is presented.
        var style = (long)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
        style = (style & ~0x80CF0000L) |
                (long)(NativeMethods.WS_CHILD | NativeMethods.WS_CLIPSIBLINGS | NativeMethods.WS_DISABLED);
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE, new IntPtr(style));

        var exStyle = (long)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle &= ~(long)(NativeMethods.WS_EX_APPWINDOW | NativeMethods.WS_EX_LAYERED);
        exStyle |= (long)(NativeMethods.WS_EX_NOREDIRECTIONBITMAP | NativeMethods.WS_EX_TRANSPARENT |
                          NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    private void AttachWindow(IntPtr hwnd, DesktopSurface desktop)
    {
        ApplyHostStyles(hwnd);
        NativeMethods.SetParent(hwnd, desktop.Parent);
        // Position below the icon view while still hidden; the surface is revealed
        // once the render thread has presented its first decoded frame.
        PositionWindow(hwnd, desktop.Parent, desktop.Anchor, show: false);
    }

    private void PositionSurface(SurfaceEntry entry, IntPtr host)
    {
        var (w, h) = PositionWindow(entry.Surface.Handle, host, entry.AnchorHandle, show: true);
        entry.Surface.RequestResize(w, h);
    }

    private (int Width, int Height) PositionWindow(IntPtr hwnd, IntPtr host, IntPtr anchor, bool show)
    {
        var bounds = ComputeTargetRect();
        var rects = new[] { bounds };
        // Convert the physical screen rectangle into the desktop parent's client coordinates.
        NativeMethods.MapWindowPoints(IntPtr.Zero, host, rects, 1);
        var x = rects[0].Left;
        var y = rects[0].Top;
        var w = Math.Max(2, rects[0].Right - rects[0].Left);
        var h = Math.Max(2, rects[0].Bottom - rects[0].Top);

        // Z-order: sit directly below the icon view (SHELLDLL_DefView) and above any
        // other wallpaper surfaces sharing the same parent.
        var anchorValid = anchor != IntPtr.Zero &&
                          NativeMethods.IsWindow(anchor) &&
                          NativeMethods.GetParent(anchor) == host;
        var insertAfter = anchorValid ? anchor : IntPtr.Zero; // HWND_TOP when no anchor exists
        var flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED |
                    (show ? NativeMethods.SWP_SHOWWINDOW : 0);
        var ok = NativeMethods.SetWindowPos(hwnd, insertAfter, x, y, w, h, flags);
        if (!ok)
        {
            var err = Marshal.GetLastWin32Error();
            AppLog.Warn($"SetWindowPos on desktop host failed (Win32 {err}); using {w}Ã—{h} at ({x},{y}).");
        }
        else
        {
            EnsureWorkerWAtBottom(host);
        }

        return (w, h);
    }

    private void ShowWhenReady(DxgiVideoSurface video, SurfaceEntry entry)
    {
        if (!video.WaitForFirstFrame(2000))
            AppLog.Warn("First desktop frame took longer than expected; showing the surface anyway.");
        if (_disposed || !NativeMethods.IsWindow(entry.Surface.Handle)) return;
        NativeMethods.ShowWindow(entry.Surface.Handle, NativeMethods.SW_SHOWNOACTIVATE);
        PositionSurface(entry, entry.ParentHandle);
    }

    private void CloseSurfaces()
    {
        foreach (var entry in _surfaces.ToList())
        {
            try
            {
                entry.Surface.Dispose();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Desktop surface close issue: " + ex.Message);
            }
        }
        _surfaces.Clear();
    }

    private void Reattach(string reason)
    {
        if (_disposed || _appliedItem is null) return;

        var desktop = DesktopSurfaceLocator.Find(out var strategy);
        if (!desktop.IsValid)
        {
            if (_status.State != DesktopHostState.Error)
            {
                AppLog.Warn($"Desktop surface not found during recovery ({reason}); retrying.");
                SetStatus(DesktopHostState.Error, "Waiting for the desktop to come back",
                    "Explorer's desktop surface is restarting. Z8Wall will restore your wallpaper automatically.", true);
            }
            return;
        }

        var needsRebuild = _surfaces.Count == 0 ||
                           _surfaces.Any(e => !NativeMethods.IsWindow(e.Surface.Handle) || e.Surface.IsFaulted);
        try
        {
            if (needsRebuild)
            {
                AppLog.Info($"Rebuilding desktop host surface ({reason}) via {strategy}.");
                CloseSurfaces();
                var target = ComputeTargetRect();
                var width = Math.Max(2, target.Right - target.Left);
                var height = Math.Max(2, target.Bottom - target.Top);
                var video = new DxgiVideoSurface(_appliedItem.FilePath, width, height, _loop,
                    hwnd => AttachWindow(hwnd, desktop));
                var entry = new SurfaceEntry(video)
                {
                    ParentHandle = desktop.Parent,
                    AnchorHandle = desktop.Anchor
                };
                video.Ended += () => OnSurfaceEnded(video);
                _surfaces.Add(entry);
                _lastDesiredPlaying = false;
                SyncPlayback(force: true);
                video.Go();
                ShowWhenReady(video, entry);
            }
            else
            {
                foreach (var entry in _surfaces)
                {
                    var hwnd = entry.Surface.Handle;
                    if (NativeMethods.GetParent(hwnd) != desktop.Parent ||
                        entry.ParentHandle != desktop.Parent ||
                        entry.AnchorHandle != desktop.Anchor)
                    {
                        ApplyHostStyles(hwnd);
                        NativeMethods.SetParent(hwnd, desktop.Parent);
                        entry.ParentHandle = desktop.Parent;
                        entry.AnchorHandle = desktop.Anchor;
                    }
                    PositionSurface(entry, desktop.Parent);
                }
            }

            _lastLayoutSignature = LayoutSignature();
            AppLog.Info($"Desktop host ready after {reason} (parent=0x{desktop.Parent.ToInt64():X}, strategy={strategy}).");
            UpdateStatus();
        }
        catch (Exception ex)
        {
            AppLog.Error($"Desktop host recovery failed ({reason}).", ex);
            SetStatus(DesktopHostState.Error, "Desktop host recovery failed",
                "Z8Wall could not reattach to the desktop. It will try again automatically. " + ex.Message, true);
        }
    }

    public void SetAutoPause(PauseDecision decision)
    {
        if (_disposed) return;
        if (_autoPause == decision) return;
        _autoPause = decision;
        SyncPlayback(force: false);
        UpdateStatus();
    }

    public void SetManualPaused(bool paused)
    {
        if (_disposed) return;
        if (_manualPaused == paused) return;
        _manualPaused = paused;
        if (!paused) _ended = false;
        SyncPlayback(force: false);
        UpdateStatus();
    }

    public void SetPlaybackSettings(double volume, bool muted, bool loop)
    {
        if (_disposed) return;
        var loopChanged = _loop != loop;
        _loop = loop;
        if (loop && loopChanged) _ended = false;
        foreach (var entry in _surfaces) entry.Surface.SetLoop(_loop);
        if (loopChanged && _loop) SyncPlayback(force: false);
        UpdateStatus();
    }

    public void UpdateMonitorPreference(string monitorPreference)
    {
        if (_disposed) return;
        var resolved = ResolvePreference(monitorPreference, out _);
        if (string.Equals(resolved, _preference, StringComparison.OrdinalIgnoreCase)) return;
        _preference = resolved;
        if (_appliedItem is null) return;
        try
        {
            foreach (var entry in _surfaces) PositionSurface(entry, entry.ParentHandle);
            UpdateStatus();
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not move wallpaper to the selected display.", ex);
        }
    }

    private bool DesiredPlaying() => !_manualPaused && !_autoPause.ShouldPause && !(_ended && !_loop);

    private void SyncPlayback(bool force)
    {
        if (_appliedItem is null || _surfaces.Count == 0) return;
        var desired = DesiredPlaying();
        if (!force && desired == _lastDesiredPlaying) return;
        _lastDesiredPlaying = desired;

        foreach (var entry in _surfaces)
        {
            try
            {
                entry.Surface.SetPlaying(desired);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Desktop playback state change failed: " + ex.Message);
            }
        }
    }

    private void UpdateStatus()
    {
        if (_appliedItem is null)
        {
            if (_status.State != DesktopHostState.Error)
                SetStatus(DesktopHostState.Idle, "No wallpaper applied", "Select a wallpaper and choose Apply Wallpaper.", false);
            return;
        }

        var display = DisplayService.DisplayNameFor(EffectiveMonitorPreference);
        var detail = $"{_appliedItem.Name} Â· {display}";

        if (_manualPaused)
        {
            SetStatus(DesktopHostState.Paused, "Desktop paused by you", detail, false);
        }
        else if (_autoPause.ShouldPause)
        {
            SetStatus(DesktopHostState.Paused, $"Desktop paused Â· {_autoPause.Reason}", _autoPause.Detail, false);
        }
        else if (_ended && !_loop)
        {
            SetStatus(DesktopHostState.Paused, "Desktop playback finished", "Loop is off. Press Play to start it again.", false);
        }
        else
        {
            SetStatus(DesktopHostState.Live, "Live on desktop", detail + " Â· Playing behind your icons", false);
        }
    }

    private void SetStatus(DesktopHostState state, string message, string detail, bool force)
    {
        var next = new DesktopHostStatus(state, message, detail, _surfaces.Count, DateTime.Now);
        if (!force &&
            _status.State == next.State &&
            _status.Message == next.Message &&
            _status.Detail == next.Detail &&
            _status.HostCount == next.HostCount)
        {
            return;
        }
        _status = next;
        try
        {
            StatusChanged?.Invoke(next);
        }
        catch (Exception ex)
        {
            AppLog.Error("Host status subscriber failed.", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        }
        catch
        {
        }
        _guardTimer.Stop();
        CloseSurfaces();
        _appliedItem = null;
        try
        {
            _messageSink?.RemoveHook(WndProc);
            _messageSink?.Dispose();
        }
        catch
        {
        }
    }
}

/// <summary>
/// A window that can host the live wallpaper surface plus the sibling that should sit
/// directly above it (the desktop icon view, <c>SHELLDLL_DefView</c>).
/// </summary>
public readonly record struct DesktopSurface(IntPtr Parent, IntPtr Anchor)
{
    public bool IsValid => Parent != IntPtr.Zero;
}

/// <summary>
/// Locates where Explorer draws the desktop below its icons.
/// Windows 11 24H2+ keeps <c>SHELLDLL_DefView</c> and the wallpaper <c>WorkerW</c> as
/// children of <c>Progman</c>; classic Windows 10/11 hosts <c>SHELLDLL_DefView</c> in a
/// top-level <c>WorkerW</c>. In both layouts, the icon view's parent is the right host
/// and placing the video directly behind the icon view puts it above the static
/// wallpaper (and above other wallpaper helpers such as Lively's mpv surface) while
/// keeping desktop icons and clicks on top.
/// </summary>
public static class DesktopSurfaceLocator
{
    public static DesktopSurface Find(out string strategy)
    {
        strategy = "none";
        var progman = NativeMethods.FindWindowW("Progman", null);
        if (progman != IntPtr.Zero)
        {
            if (IsRaisedDesktop(progman))
                EnsureWallpaperWorker(progman);
            else
                TryActivateClassicWorkerW(progman);
        }

        var defView = FindDefView(progman);
        if (defView != IntPtr.Zero)
        {
            var owner = NativeMethods.GetParent(defView);
            if (owner != IntPtr.Zero)
            {
                // Windows 11 24H2+ "raised desktop" keeps SHELLDLL_DefView as a child of a
                // WS_EX_NOREDIRECTIONBITMAP Progman; classic builds host it in a WorkerW.
                strategy = owner == progman ? "Progman below icons" : "WorkerW below icons";
                return new DesktopSurface(owner, defView);
            }
        }

        if (progman != IntPtr.Zero)
        {
            strategy = "Progman fallback";
            return new DesktopSurface(progman, IntPtr.Zero);
        }

        return default;
    }

    /// <summary>
    /// True for the Windows 11 24H2+ "raised desktop" layout: Progman carries
    /// WS_EX_NOREDIRECTIONBITMAP and Explorer renders the wallpaper in a WorkerW child
    /// that has to sit below our video surface.
    /// </summary>
    public static bool IsRaisedDesktop(IntPtr progman) =>
        progman != IntPtr.Zero &&
        ((long)NativeMethods.GetWindowLongPtr(progman, NativeMethods.GWL_EXSTYLE) &
         NativeMethods.WS_EX_NOREDIRECTIONBITMAP) != 0;

    /// <summary>
    /// Makes sure Explorer's raised-desktop wallpaper WorkerW exists as a child of
    /// Progman. Only the (0xD, 1) variant may be used here: the (0xD, 0) message used
    /// on classic desktops removes that WorkerW again, leaving the desktop without its
    /// wallpaper layer so the static background paints over our surface.
    /// </summary>
    public static bool EnsureWallpaperWorker(IntPtr progman)
    {
        if (progman == IntPtr.Zero) return false;
        if (FindWallpaperWorker(progman) != IntPtr.Zero) return true;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                NativeMethods.SendMessageTimeoutW(progman, 0x052C, new IntPtr(0xD), new IntPtr(1),
                    NativeMethods.SMTO_ABORTIFHUNG, 1000, out _);
            }
            catch (Exception ex)
            {
                AppLog.Warn("WorkerW activation message failed: " + ex.Message);
            }

            for (var wait = 0; wait < 10; wait++)
            {
                if (FindWallpaperWorker(progman) != IntPtr.Zero)
                {
                    AppLog.Info("Spawned Explorer's raised-desktop WorkerW wallpaper layer.");
                    return true;
                }
                Thread.Sleep(40);
            }
        }
        AppLog.Warn("Explorer did not create the raised-desktop WorkerW wallpaper layer.");
        return false;
    }

    private static IntPtr FindWallpaperWorker(IntPtr parent) =>
        parent == IntPtr.Zero ? IntPtr.Zero : NativeMethods.FindWindowExW(parent, IntPtr.Zero, "WorkerW", null);

    private static void TryActivateClassicWorkerW(IntPtr progman)
    {
        try
        {
            NativeMethods.SendMessageTimeoutW(progman, 0x052C, new IntPtr(0xD), IntPtr.Zero,
                NativeMethods.SMTO_ABORTIFHUNG, 800, out _);
            NativeMethods.SendMessageTimeoutW(progman, 0x052C, IntPtr.Zero, IntPtr.Zero,
                NativeMethods.SMTO_ABORTIFHUNG, 800, out _);
        }
        catch (Exception ex)
        {
            AppLog.Warn("WorkerW activation message failed: " + ex.Message);
        }
    }

    private static IntPtr FindDefView(IntPtr progman)
    {
        if (progman != IntPtr.Zero)
        {
            var direct = NativeMethods.FindWindowExW(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (direct != IntPtr.Zero) return direct;

            var nested = IntPtr.Zero;
            NativeMethods.EnumChildWindows(progman, (hWnd, _) =>
            {
                if (!string.Equals(GetClassName(hWnd), "SHELLDLL_DefView", StringComparison.Ordinal)) return true;
                nested = hWnd;
                return false;
            }, IntPtr.Zero);
            if (nested != IntPtr.Zero) return nested;
        }

        // Classic layout: a top-level WorkerW owns the icon view.
        var found = IntPtr.Zero;
        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (!string.Equals(GetClassName(hWnd), "WorkerW", StringComparison.Ordinal)) return true;
            var child = NativeMethods.FindWindowExW(hWnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (child == IntPtr.Zero) return true;
            found = child;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private static string GetClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        NativeMethods.GetClassNameW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }
}

