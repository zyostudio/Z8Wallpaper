namespace Z8Wall.Services;

public sealed record MonitorInfo(
    string DeviceName,
    string Label,
    string ShortLabel,
    int Left,
    int Top,
    int Width,
    int Height,
    bool IsPrimary,
    int Number)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

/// <summary>Enumerates connected displays in physical pixels.</summary>
public static class DisplayService
{
    public static IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var raw = new List<(string Device, int L, int T, int W, int H, bool Primary)>();
        try
        {
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref NativeMethods.RECT rect, IntPtr data) =>
            {
                var info = new NativeMethods.MONITORINFOEX
                {
                    cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFOEX>(),
                    szDevice = string.Empty
                };
                if (NativeMethods.GetMonitorInfoW(hMonitor, ref info))
                {
                    raw.Add((
                        info.szDevice ?? string.Empty,
                        info.rcMonitor.Left,
                        info.rcMonitor.Top,
                        info.rcMonitor.Width,
                        info.rcMonitor.Height,
                        (info.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) != 0));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Display enumeration failed: " + ex.Message);
        }

        var ordered = raw.OrderBy(m => m.Primary ? 0 : 1).ThenBy(m => m.L).ThenBy(m => m.T).ToList();
        if (ordered.Count == 0)
        {
            ordered.Add(("\\\\.\\DISPLAY1", 0, 0, 1920, 1080, true));
        }

        var result = new List<MonitorInfo>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            var m = ordered[i];
            var number = ParseDisplayNumber(m.Device, i + 1);
            var primary = m.Primary ? " · Primary" : string.Empty;
            var label = $"Display {number} · {m.W} × {m.H}{primary}";
            result.Add(new MonitorInfo(m.Device, label, $"Display {number}", m.L, m.T, m.W, m.H, m.Primary, number));
        }
        return result;
    }

    public static string DisplayNameFor(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName) || string.Equals(deviceName, "All", StringComparison.OrdinalIgnoreCase))
            return "All displays";
        var match = GetMonitors().FirstOrDefault(m => string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
        return match?.Label ?? "All displays";
    }

    private static int ParseDisplayNumber(string? device, int fallback)
    {
        if (string.IsNullOrWhiteSpace(device)) return fallback;
        var digits = new string(device.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) && n > 0 ? n : fallback;
    }
}
