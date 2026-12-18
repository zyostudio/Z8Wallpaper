using System.Runtime.InteropServices;
using Z8Wall.Models;

namespace Z8Wall.Services;

/// <summary>Battery / AC state from GetSystemPowerStatus. No extra dependency required.</summary>
public sealed record PowerInfo(bool OnAc, bool HasBattery, int BatteryPercent, string SourceText)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    public static PowerInfo Get()
    {
        try
        {
            if (GetSystemPowerStatus(out var s))
            {
                var onAc = s.AcLineStatus != 0; // 0 = offline/battery, 1 = online, 255 = unknown (safe: treat as AC)
                var hasBattery = s.BatteryFlag != 128 && s.BatteryFlag != 255;
                var percent = s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : -1;
                var sourceText = onAc
                    ? "AC power"
                    : hasBattery && percent >= 0
                        ? $"Battery {percent}%"
                        : "On battery";
                if (onAc && hasBattery && percent >= 0 && percent < 100)
                {
                    sourceText = $"AC power · Battery {percent}%";
                }
                return new PowerInfo(onAc, hasBattery, percent, sourceText);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("GetSystemPowerStatus failed: " + ex.Message);
        }

        return new PowerInfo(true, false, -1, "Power source unavailable");
    }
}

/// <summary>Preset descriptions, telemetry cadence and auto-pause policy in one place.</summary>
public static class PerformancePolicy
{
    public static string DisplayName(PerformancePreset preset) => preset switch
    {
        PerformancePreset.Automatic => "Automatic",
        PerformancePreset.BatterySaver => "Battery Saver",
        PerformancePreset.Balanced => "Balanced",
        PerformancePreset.HighQuality => "High Quality",
        _ => "Automatic"
    };

    public static string ShortDescription(PerformancePreset preset) => preset switch
    {
        PerformancePreset.Automatic => "Adapts to AC power or battery",
        PerformancePreset.BatterySaver => "Lower background activity",
        PerformancePreset.Balanced => "Smooth playback, moderate cost",
        PerformancePreset.HighQuality => "Full visual quality, no throttling",
        _ => "Adapts to AC power or battery"
    };

    public static string LongDescription(PerformancePreset preset) => preset switch
    {
        PerformancePreset.Automatic =>
            "Detects AC power or battery and adapts automatically. On battery it slows telemetry to 2 seconds and pauses the wallpaper when \"Pause on battery\" is enabled.",
        PerformancePreset.BatterySaver =>
            "Keeps background work minimal with telemetry every 3 seconds. Combined with \"Pause on battery\", the wallpaper rests while unplugged. No FPS cap is claimed; playback quality follows Windows media settings.",
        PerformancePreset.Balanced =>
            "Smooth wallpaper playback with live telemetry every 1 second. A good default for everyday desktop use.",
        PerformancePreset.HighQuality =>
            "Prioritizes visual quality and keeps desktop playback fully active whenever no pause rule matches. Telemetry runs every 1 second.",
        _ => string.Empty
    };

    public static int TelemetryIntervalMs(PerformancePreset preset, PowerInfo power) => preset switch
    {
        PerformancePreset.Automatic => power.OnAc ? 1000 : 2000,
        PerformancePreset.BatterySaver => 3000,
        PerformancePreset.Balanced => 1000,
        PerformancePreset.HighQuality => 1000,
        _ => 1000
    };

    public static string BehaviorSummary(AppSettings s)
    {
        var parts = new List<string>();
        if (s.PauseOnFullscreenApps) parts.Add("fullscreen apps");
        if (s.PauseOnGames) parts.Add("games");
        if (s.PauseOnMaximizedWindows) parts.Add("maximized windows");
        if (s.PauseOnBattery) parts.Add("battery power");
        return parts.Count == 0 ? "Auto-pause is off" : "Pause for " + string.Join(", ", parts);
    }

    public static PauseDecision EvaluatePause(AppSettings s, ForegroundActivity activity, PowerInfo power)
    {
        if (activity.IsValid)
        {
            if (s.PauseOnFullscreenApps && activity.IsFullscreen)
            {
                return new PauseDecision(true, "Fullscreen app", $"Paused while {activity.ProcessDisplay} is fullscreen.");
            }

            if (s.PauseOnGames && activity.IsGame)
            {
                var signal = string.IsNullOrWhiteSpace(activity.GameSignal) ? "game detected" : activity.GameSignal;
                return new PauseDecision(true, "Game detected", $"Paused while {activity.ProcessDisplay} is in the foreground ({signal}).");
            }

            if (s.PauseOnMaximizedWindows && activity.IsMaximized)
            {
                return new PauseDecision(true, "Maximized window", $"Paused while {activity.ProcessDisplay} is maximized.");
            }
        }

        if (s.PauseOnBattery && !power.OnAc)
        {
            return new PauseDecision(true, "On battery", $"Paused while on battery ({power.SourceText}).");
        }

        return new PauseDecision(false, "None", activity.IsValid
            ? $"No pause rule matches {activity.ProcessDisplay} ({activity.WindowKind.ToLowerInvariant()})."
            : "No blocking foreground activity detected.");
    }
}
