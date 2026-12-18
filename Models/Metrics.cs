namespace Z8Wall.Models;

/// <summary>One live sample of the machine's telemetry.</summary>
public sealed record SystemMetrics(
    DateTime Timestamp,
    double RamPercent,
    double RamUsedGb,
    double RamTotalGb,
    double CpuPercent,
    double DownloadBytesPerSec,
    double UploadBytesPerSec,
    string RamValueText,
    string RamPercentText,
    string CpuValueText,
    string DownloadText,
    string UploadText)
{
    public static readonly SystemMetrics Empty = new(
        DateTime.MinValue, 0, 0, 0, 0, 0, 0,
        "-- / -- GB", "--%", "--%", "0 KB/s", "0 KB/s");
}

/// <summary>Foreground window classification used by background auto-pause.</summary>
public sealed record ForegroundActivity(
    IntPtr Hwnd,
    int ProcessId,
    string ProcessName,
    string WindowTitle,
    string ExecutablePath,
    bool IsFullscreen,
    bool IsMaximized,
    bool IsGame,
    bool IsD3DFullscreen,
    string GameSignal)
{
    public static readonly ForegroundActivity Empty = new(
        IntPtr.Zero, 0, string.Empty, string.Empty, string.Empty,
        false, false, false, false, string.Empty);

    public bool IsValid => Hwnd != IntPtr.Zero;

    public string ProcessDisplay => string.IsNullOrWhiteSpace(ProcessName)
        ? "Foreground window"
        : ProcessName;

    public string WindowKind => IsFullscreen ? "Fullscreen" : IsMaximized ? "Maximized" : "Windowed";

    public string DetectionSummary
    {
        get
        {
            if (!IsValid) return "No foreground application detected";
            var tags = new List<string> { WindowKind };
            if (IsGame) tags.Add("Game");
            if (IsD3DFullscreen) tags.Add("D3D fullscreen");
            return $"{ProcessDisplay} · {string.Join(" · ", tags)}";
        }
    }
}

public sealed record PauseDecision(bool ShouldPause, string Reason, string Detail);

public sealed record DesktopHostStatus(
    DesktopHostState State,
    string Message,
    string Detail,
    int HostCount,
    DateTime UpdatedAt)
{
    public static readonly DesktopHostStatus Idle = new(
        DesktopHostState.Idle, "No wallpaper applied", "Select a wallpaper and choose Apply Wallpaper.", 0, DateTime.Now);
}
