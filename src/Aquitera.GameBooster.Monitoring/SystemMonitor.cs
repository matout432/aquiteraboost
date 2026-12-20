using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Aquitera.GameBooster.Monitoring;

public sealed record SystemSample(
    DateTime TimestampUtc,
    double? CpuPercent,
    IReadOnlyList<double> PerCoreCpuPercent,
    double? GpuPercent,
    long MemoryTotalBytes,
    long MemoryAvailableBytes,
    int MemoryLoadPercent,
    long CommitLimitBytes,
    long CommitUsedBytes,
    long? VramUsedBytes)
{
    public long MemoryUsedBytes => MemoryTotalBytes - MemoryAvailableBytes;
}

/// <summary>
/// Samples real system load. Rate counters need two readings, so the first call returns
/// null CPU/GPU values: callers must treat null as "not measured yet", never as 0.
/// Not thread-safe: call <see cref="Sample"/> from one thread at a time.
/// </summary>
public sealed class SystemMonitor
{
    private readonly RawCategorySampler _cpu = new("Processor Information", "% Processor Utility");
    private readonly RawCategorySampler _gpu = new("GPU Engine", "Utilization Percentage");
    private readonly RawCategorySampler _vram = new("GPU Adapter Memory", "Dedicated Usage");

    public SystemSample Sample()
    {
        double? cpuTotal = null;
        var perCore = new List<double>();
        var cpu = _cpu.Next();
        if (cpu is not null)
        {
            foreach (var (instance, value) in cpu.OrderBy(kv => kv.Key, CoreOrder.Instance))
            {
                var clamped = Math.Clamp(value, 0, 100);
                if (instance == "_Total") cpuTotal = clamped;
                else if (!instance.EndsWith("_Total", StringComparison.Ordinal)) perCore.Add(clamped);
            }
        }

        double? gpu = null;
        var engines = _gpu.Next();
        if (engines is { Count: > 0 })
        {
            // Same method as Task Manager: sum per engine type across processes, take the busiest type.
            gpu = engines
                .GroupBy(kv => EngineType(kv.Key))
                .Select(g => g.Sum(kv => kv.Value))
                .DefaultIfEmpty(0)
                .Max();
            gpu = Math.Clamp(gpu.Value, 0, 100);
        }
        else if (engines is not null)
        {
            gpu = 0; // counters exist, no engine is active
        }

        // Dedicated VRAM in use, per adapter; the busiest adapter is the discrete GPU on hybrid systems.
        long? vram = _vram.Next() is { Count: > 0 } adapters ? (long)adapters.Values.Max() : null;

        var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref mem)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        return new SystemSample(
            DateTime.UtcNow, cpuTotal, perCore, gpu,
            (long)mem.ullTotalPhys, (long)mem.ullAvailPhys, (int)mem.dwMemoryLoad,
            (long)mem.ullTotalPageFile, (long)(mem.ullTotalPageFile - mem.ullAvailPageFile),
            vram);
    }

    private static string EngineType(string instance)
    {
        var i = instance.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
        return i < 0 ? instance : instance[(i + 8)..];
    }

    /// <summary>Orders "0,0", "0,1" ... "0,10" numerically.</summary>
    private sealed class CoreOrder : IComparer<string>
    {
        public static readonly CoreOrder Instance = new();
        public int Compare(string? x, string? y)
        {
            static (int, int) Key(string? s)
            {
                var parts = (s ?? "").Split(',');
                return parts.Length == 2 && int.TryParse(parts[0], out var a) && int.TryParse(parts[1], out var b) ? (a, b) : (int.MaxValue, int.MaxValue);
            }
            var c = Key(x).CompareTo(Key(y));
            return c != 0 ? c : string.CompareOrdinal(x, y);
        }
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
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}

/// <summary>
/// Reads every instance of one counter in a single call (ReadCategory) and turns raw samples
/// into calculated values using the previous reading. Avoids creating one PerformanceCounter per
/// instance, which matters for "GPU Engine" (hundreds of short-lived instances).
/// </summary>
internal sealed class RawCategorySampler(string category, string counter)
{
    private Dictionary<string, CounterSample> _previous = new(StringComparer.Ordinal);
    private bool _unavailable;

    /// <summary>Null if the category does not exist on this system.</summary>
    public Dictionary<string, double>? Next()
    {
        if (_unavailable) return null;
        InstanceDataCollectionCollection data;
        try
        {
            if (!PerformanceCounterCategory.Exists(category)) { _unavailable = true; return null; }
            data = new PerformanceCounterCategory(category).ReadCategory();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }

        var collection = data[counter];
        if (collection is null) return null;

        var current = new Dictionary<string, CounterSample>(StringComparer.Ordinal);
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (InstanceData instance in collection.Values)
        {
            current[instance.InstanceName] = instance.Sample;
            if (_previous.TryGetValue(instance.InstanceName, out var prev))
                result[instance.InstanceName] = CounterSample.Calculate(prev, instance.Sample);
        }
        _previous = current;
        return result;
    }
}
