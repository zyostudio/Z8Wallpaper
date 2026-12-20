using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Z8Wall.Models;

namespace Z8Wall.Services;

/// <summary>
/// Samples RAM (GlobalMemoryStatusEx), CPU (GetSystemTimes deltas) and network
/// throughput (NetworkInterface statistics) on a background timer.
/// </summary>
public sealed class SystemMonitorService : IDisposable
{
    private readonly object _gate = new();
    private readonly Timer _timer;
    private int _intervalMs = 1000;
    private int _busy;
    private bool _disposed;
    private bool _started;

    public bool HasSample { get; private set; }

    private bool _hasCpuSample;
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;

    private bool _hasNetworkSample;
    private long _prevReceived;
    private long _prevSent;
    private long _prevNetTickMs;

    private long _lastErrorLogTick;
    private NetworkInterface[] _networkSelection = Array.Empty<NetworkInterface>();
    private long _nextNetworkSelectionTick;

    private static readonly string[] VirtualAdapterHints =
    {
        "virtual", "vmware", "virtualbox", "hyper-v", "vethernet", "tap-windows", "wintun",
        "tailscale", "zerotier", "loopback", "bluetooth", "npcap", "vpn", "wireguard",
        "openvpn", "pseudo", "tunnel", "teredo", "isatap", "6to4", "wan miniport", "wi-fi direct"
    };

    public event Action<SystemMetrics>? MetricsUpdated;

    public SystemMonitorService()
    {
        _timer = new Timer(OnTick, null, Timeout.Infinite, Timeout.Infinite);
    }

    public int IntervalMs
    {
        get { lock (_gate) return _intervalMs; }
    }

    public bool IsRunning
    {
        get { lock (_gate) return _started && !_disposed; }
    }

    public void Start(int intervalMs)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _intervalMs = Math.Clamp(intervalMs, 500, 10_000);
            _started = true;
            _timer.Change(0, _intervalMs);
        }
    }

    public void Stop()
    {
        if (_disposed) return;
        lock (_gate)
        {
            _started = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    public void SetInterval(int intervalMs)
    {
        intervalMs = Math.Clamp(intervalMs, 500, 10_000);
        lock (_gate)
        {
            if (_disposed || _intervalMs == intervalMs) return;
            _intervalMs = intervalMs;
            if (_started) _timer.Change(_intervalMs, _intervalMs);
        }
    }

    private void OnTick(object? state)
    {
        if (Volatile.Read(ref _disposed)) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;

        try
        {
            var metrics = Sample();
            HasSample = true;
            try
            {
                MetricsUpdated?.Invoke(metrics);
            }
            catch (Exception ex)
            {
                AppLog.Error("System monitor subscriber failed.", ex);
            }
        }
        catch (Exception ex)
        {
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastErrorLogTick) > 30_000)
            {
                Interlocked.Exchange(ref _lastErrorLogTick, now);
                AppLog.Error("System telemetry sample failed.", ex);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private SystemMetrics Sample()
    {
        var ram = SampleRam(out var ramUsedGb, out var ramTotalGb, out var ramPercent);
        var cpu = SampleCpu();
        SampleNetwork(out var downBps, out var upBps);

        var ramValue = ram ? $"{ramUsedGb:0.0} / {ramTotalGb:0.0} GB" : "-- / -- GB";
        var ramPctText = ram ? $"{Math.Round(ramPercent):0}%" : "--%";
        var cpuText = $"{Math.Round(cpu):0}%";
        return new SystemMetrics(
            DateTime.Now,
            ram ? ramPercent : 0,
            ramUsedGb,
            ramTotalGb,
            cpu,
            downBps,
            upBps,
            ramValue,
            ramPctText,
            cpuText,
            FormatRate(downBps),
            FormatRate(upBps));
    }

    private static bool SampleRam(out double usedGb, out double totalGb, out double percent)
    {
        usedGb = totalGb = percent = 0;
        try
        {
            var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0) return false;
            var used = status.ullTotalPhys - status.ullAvailPhys;
            totalGb = status.ullTotalPhys / (1024.0 * 1024 * 1024);
            usedGb = used / (1024.0 * 1024 * 1024);
            percent = used * 100.0 / status.ullTotalPhys;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private double SampleCpu()
    {
        try
        {
            if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime)) return 0;
            var idle = ToUInt64(idleTime);
            var kernel = ToUInt64(kernelTime);
            var user = ToUInt64(userTime);

            double usage = 0;
            if (_hasCpuSample)
            {
                // Kernel time includes idle time on Windows.
                var idleDelta = idle >= _prevIdle ? idle - _prevIdle : 0;
                var kernelDelta = kernel >= _prevKernel ? kernel - _prevKernel : 0;
                var userDelta = user >= _prevUser ? user - _prevUser : 0;
                var total = kernelDelta + userDelta;
                if (total > 0)
                {
                    var busy = total > idleDelta ? total - idleDelta : 0;
                    usage = Math.Clamp(busy * 100.0 / total, 0.0, 100.0);
                }
            }

            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasCpuSample = true;
            return usage;
        }
        catch
        {
            return 0;
        }
    }

    private void SampleNetwork(out double downloadBps, out double uploadBps)
    {
        downloadBps = uploadBps = 0;
        try
        {
            var now = Environment.TickCount64;
            if (_networkSelection.Length == 0 || now >= _nextNetworkSelectionTick)
            {
                _networkSelection = SelectNetworkInterfaces();
                _nextNetworkSelectionTick = now + 10_000;
            }

            long received = 0, sent = 0;
            foreach (var ni in _networkSelection)
            {
                try
                {
                    var stats = ni.GetIPv4Statistics();
                    received += Math.Max(0, stats.BytesReceived);
                    sent += Math.Max(0, stats.BytesSent);
                }
                catch
                {
                    // An adapter may disappear; force a selection refresh on the next sample.
                    _nextNetworkSelectionTick = 0;
                }
            }

            if (_hasNetworkSample && now > _prevNetTickMs)
            {
                var elapsedSeconds = (now - _prevNetTickMs) / 1000.0;
                var rxDelta = received >= _prevReceived ? received - _prevReceived : 0;
                var txDelta = sent >= _prevSent ? sent - _prevSent : 0;
                downloadBps = rxDelta / elapsedSeconds;
                uploadBps = txDelta / elapsedSeconds;
            }

            _prevReceived = received;
            _prevSent = sent;
            _prevNetTickMs = now;
            _hasNetworkSample = true;
        }
        catch
        {
            _networkSelection = Array.Empty<NetworkInterface>();
            _nextNetworkSelectionTick = 0;
            downloadBps = uploadBps = 0;
        }
    }

    private static NetworkInterface[] SelectNetworkInterfaces()
    {
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces();
            var candidates = new List<NetworkInterface>();
            var fallback = new List<NetworkInterface>();

            foreach (var ni in interfaces)
            {
                try
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                    var descriptor = (ni.Name + " " + ni.Description).ToLowerInvariant();
                    var isVirtual = VirtualAdapterHints.Any(h => descriptor.Contains(h, StringComparison.Ordinal));
                    if (isVirtual) continue;

                    var isPhysicalType =
                        ni.NetworkInterfaceType is
                            NetworkInterfaceType.Ethernet or
                            NetworkInterfaceType.GigabitEthernet or
                            NetworkInterfaceType.Wireless80211 or
                            NetworkInterfaceType.Ppp or
                            NetworkInterfaceType.AsymmetricDsl or
                            NetworkInterfaceType.RateAdaptDsl or
                            NetworkInterfaceType.SymmetricDsl ||
                        (int)ni.NetworkInterfaceType is 243 or 244; // Wwanpp / Wwanpp2 mobile broadband

                    if (isPhysicalType) candidates.Add(ni);
                    else fallback.Add(ni);
                }
                catch
                {
                    // An adapter can disappear mid-enumeration; ignore it.
                }
            }

            return (candidates.Count > 0 ? candidates : fallback).ToArray();
        }
        catch
        {
            return Array.Empty<NetworkInterface>();
        }
    }

    public static string FormatRate(double bytesPerSecond)
    {
        if (double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond) || bytesPerSecond <= 0)
            return "0 KB/s";
        if (bytesPerSecond < 1024)
        {
            return bytesPerSecond < 1 ? "0 KB/s" : $"{bytesPerSecond / 1024.0:0.0} KB/s";
        }
        if (bytesPerSecond < 1024.0 * 1024)
        {
            var kb = bytesPerSecond / 1024.0;
            return kb < 100 ? $"{kb:0.0} KB/s" : $"{kb:0} KB/s";
        }
        return $"{bytesPerSecond / (1024.0 * 1024):0.00} MB/s";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_gate)
        {
            _timer.Dispose();
        }
    }

    private static ulong ToUInt64(FileTime ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);
}
