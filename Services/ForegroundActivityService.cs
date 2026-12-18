using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Z8Wall.Models;

namespace Z8Wall.Services;

/// <summary>
/// Classifies the current foreground window as fullscreen, maximized or a game so
/// the auto-pause policy can act on it. Runs on the UI thread and uses cheap Win32 calls.
/// </summary>
public sealed class ForegroundActivityService
{
    private const int QunsRunningD3DFullScreen = 3;

    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost", "SearchHost", "SearchApp", "ShellExperienceHost", "TextInputHost",
        "LockApp", "ApplicationFrameHost_Shell", "explorer_windows", "Z8Wall"
    };

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "MultitaskingViewFrame", "ForegroundStaging", "TaskListThumbnailWnd"
    };

    private static readonly HashSet<string> KnownGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs2", "csgo", "dota2", "valorant", "league of legends", "leagueclientux", "genshinimpact",
        "starrail", "zenlesszonezero", "fortniteclient-win64-shipping", "r5apex", "r5apex_dx12",
        "overwatch", "destiny2", "minecraft", "witcher3", "cyberpunk2077", "gta5", "gtav",
        "rdr2", "eldenring", "sekiro", "armoredcore6", "hogwartslegacy", "spiderman", "spider-man",
        "bg3", "bg3_dx11", "baldursgate3", "terraria", "stardew valley", "rocketleague", "rainbow six",
        "rainbowsix", "rainbowsix_dx11", "rainbowsix_vulkan", "tarkov", "escapefromtarkov", "rust",
        "pubg", "tslgame", "warframe", "pathofexile", "diablo iv", "wow", "wowclassic", "hearthstone",
        "starcraft ii", "overwatch", "smite", "paladins", "hitman3", "control_dx12", "deathstranding",
        "battlefield2042", "bf2042", "farcry6", "assassinscreedvalhalla", "acvalhalla", "horizonzerodawn",
        "godofwar", "godofwar4", "monsterhunterworld", "monsterhunterrise", "mhrise", "darksouls3",
        "darksoulsremastered", "sekiro", "nioh2", "liesofp", "stalker2", "helldivers2", "thefinals",
        "marvelrivals", "deadlock", "satisfactory", "factorio", "cities2", "cities skylines ii", "sims4",
        "vrchat", "robloxplayerbeta", "robloxplayer", "among us", "fall guys", "fallguys_client",
        "brawlhalla", "deadbydaylight", "phasmophobia", "lethal company", "repo", "contentwarning",
        "peak", "schedule i", "schedulei", "balatro", "hades", "hades2", "hollow_knight", "cuphead",
        "celeste", "undertale", "deltarune", "oriandtheblindforest", "oriandthewillofthewisps",
        "gtaiv", "gtasa", "gta3", "gtavc", "fivem", "redm", "xdefiant", "thecrew2", "forzahorizon5",
        "forzahorizon4", "forzahorizon", "f12024", "f12023", "f1_24", "f1_23", "eafc24", "fc24", "fifa23",
        "nba2k24", "nba2k25", "2k24", "madden24", "call of duty", "cod", "modernwarfare", "mw2", "mw3",
        "blackops3", "blackops4", "codhq", "warzone"
    };

    private static readonly string[] GamePathHints =
    {
        "\\steamapps\\common\\", "\\epic games\\", "\\riot games\\", "\\gog games\\", "\\gog galaxy\\games\\",
        "\\xboxgames\\", "\\ea games\\", "\\battle.net\\", "\\ubisoft game launcher\\games\\",
        "\\rockstar games\\", "\\amazon games\\", "\\itch\\apps\\",
        "-win64-shipping.exe", "-win32-shipping.exe"
    };

    public ForegroundActivity Detect()
    {
        try
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return ForegroundActivity.Empty;

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            var processId = (int)pid;
            if (processId <= 0 || processId == Environment.ProcessId) return ForegroundActivity.Empty;

            var className = GetClassName(hwnd);
            if (IgnoredClasses.Contains(className))
            {
                // Desktop, taskbar and Start are shell surfaces, never a fullscreen app.
                if (className.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
                {
                    var clsProc = GetProcessName(processId);
                    if (!IgnoredProcesses.Contains(clsProc) && !IsShellProcess(clsProc))
                    {
                        // Real UWP app (e.g. a game or video app) -> keep analyzing below.
                    }
                    else return ForegroundActivity.Empty;
                }
                else
                {
                    return ForegroundActivity.Empty;
                }
            }

            var processName = GetProcessName(processId);
            if (IgnoredProcesses.Contains(processName) || IsShellProcess(processName))
            {
                return ForegroundActivity.Empty;
            }

            var title = GetWindowTitle(hwnd);
            var exePath = GetExecutablePath(pid, processName);

            NativeMethods.GetWindowRect(hwnd, out var rect);
            var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var monInfo = new NativeMethods.MONITORINFOEX
            {
                cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>(),
                szDevice = string.Empty
            };
            var haveMonitor = NativeMethods.GetMonitorInfoW(monitor, ref monInfo);
            var monRect = haveMonitor ? monInfo.rcMonitor : rect;

            var style = (uint)(long)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
            var visible = NativeMethods.IsWindowVisible(hwnd);
            var minimized = NativeMethods.IsIconic(hwnd);
            var zoomed = NativeMethods.IsZoomed(hwnd);
            var cloaked = IsCloaked(hwnd);

            var tolerance = 2;
            var coversMonitor =
                visible && !minimized && !cloaked &&
                rect.Left <= monRect.Left + tolerance &&
                rect.Top <= monRect.Top + tolerance &&
                rect.Right >= monRect.Right - tolerance &&
                rect.Bottom >= monRect.Bottom - tolerance;

            var hasCaption = (style & NativeMethods.WS_CAPTION) == NativeMethods.WS_CAPTION;
            var hasThickFrame = (style & NativeMethods.WS_THICKFRAME) != 0;

            var d3dFullscreen = QueryD3DFullscreen();
            // A maximized normal window with a frame is NOT fullscreen, even with an auto-hidden taskbar.
            var borderlessCover = coversMonitor && (!zoomed || (!hasCaption && !hasThickFrame));
            var isFullscreen = borderlessCover || (d3dFullscreen && coversMonitor);

            var isMaximized = zoomed || (coversMonitor && !isFullscreen);

            // Game detection: user notification state, known game processes, install paths.
            string gameSignal = string.Empty;
            if (d3dFullscreen)
            {
                gameSignal = "Direct3D fullscreen";
            }
            else if (KnownGames.Contains(processName))
            {
                gameSignal = "Known game executable";
            }
            else if (!string.IsNullOrWhiteSpace(exePath) &&
                     GamePathHints.Any(h => exePath.Contains(h, StringComparison.OrdinalIgnoreCase)))
            {
                gameSignal = "Game install folder";
            }

            var isGame = gameSignal.Length > 0;

            return new ForegroundActivity(
                hwnd, processId, processName, title, exePath,
                isFullscreen, isMaximized, isGame, d3dFullscreen, gameSignal);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Foreground detection failed: " + ex.Message);
            return ForegroundActivity.Empty;
        }
    }

    private static bool IsShellProcess(string processName) =>
        processName is "ShellExperienceHost" or "StartMenuExperienceHost" or "SearchHost" or "SearchApp" or "TextInputHost" or "LockApp";

    private static string GetClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        NativeMethods.GetClassNameW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(512);
        NativeMethods.GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string GetProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string GetExecutablePath(uint pid, string processName)
    {
        var handle = IntPtr.Zero;
        try
        {
            handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle == IntPtr.Zero) return string.Empty;
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return NativeMethods.QueryFullProcessImageNameW(handle, 0, sb, ref size) ? sb.ToString() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            if (handle != IntPtr.Zero) NativeMethods.CloseHandle(handle);
        }
    }

    private static bool IsCloaked(IntPtr hwnd)
    {
        try
        {
            var hr = NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out var cloaked, sizeof(int));
            return hr == 0 && cloaked != 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool QueryD3DFullscreen()
    {
        try
        {
            var hr = NativeMethods.SHQueryUserNotificationState(out var state);
            return hr == 0 && state == QunsRunningD3DFullScreen;
        }
        catch
        {
            return false;
        }
    }
}
