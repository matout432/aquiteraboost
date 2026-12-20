using Aquitera.GameBooster.Core.Localization;
using System.Globalization;
using System.Management;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using Microsoft.Win32;

namespace Aquitera.GameBooster.Hardware;

/// <summary>
/// Reads real hardware information from WMI, the CPU feature flags reported by the runtime,
/// and the display driver registry keys. Every section is collected independently: one failing
/// query adds a warning instead of failing the whole detection.
/// </summary>
public sealed class WmiHardwareDetector
{
    private const string Cimv2 = @"root\cimv2";
    private const string StorageNs = @"root\Microsoft\Windows\Storage";
    private const string DisplayClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    public HardwareSnapshot Detect()
    {
        var warnings = new List<string>();
        var cpu = Section("CPU", DetectCpu, warnings);
        var gpus = Section("GPU", DetectGpus, warnings) ?? [];
        var memory = Section(L.T("Memory"), DetectMemory, warnings);
        var board = Section(L.T("Motherboard/BIOS"), DetectBoard, warnings);
        var disks = Section(L.T("Storage"), DetectDisks, warnings) ?? [];
        var os = Section(L.T("Operating system"), DetectOs, warnings);

        warnings.Add(L.T("Temperatures, power draw and live clocks are not read yet: they need a sensor driver (planned: LibreHardwareMonitor integration)."));
        return new HardwareSnapshot(DateTime.UtcNow, cpu, gpus, memory, board, disks, os, warnings);
    }

    private static T? Section<T>(string name, Func<T> detect, List<string> warnings) where T : class
    {
        try { return detect(); }
        catch (Exception ex) { warnings.Add(L.F("{0}: detection failed ({1}: {2})", name, ex.GetType().Name, ex.Message)); return null; }
    }

    // ---------------- CPU ----------------
    private static CpuInfo DetectCpu()
    {
        var rows = Query(Cimv2, "SELECT Name, Manufacturer, Architecture, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize FROM Win32_Processor");
        if (rows.Count == 0) throw new InvalidOperationException("Win32_Processor returned no rows");

        // Multi-socket systems report one row per socket: sum the cores.
        var first = rows[0];
        var arch = Int(first, "Architecture") switch
        {
            0 => "x86", 5 => "ARM", 9 => "x64", 12 => "ARM64", var other => $"Unknown ({other})"
        };
        return new CpuInfo(
            Name: (Str(first, "Name") ?? "Unknown CPU").Trim(),
            Manufacturer: Str(first, "Manufacturer") ?? "Unknown",
            Architecture: arch,
            PhysicalCores: rows.Sum(r => Int(r, "NumberOfCores") ?? 0),
            LogicalProcessors: rows.Sum(r => Int(r, "NumberOfLogicalProcessors") ?? 0),
            MaxClockMhz: Int(first, "MaxClockSpeed"),
            L2CacheKb: Int(first, "L2CacheSize"),
            L3CacheKb: Int(first, "L3CacheSize"),
            InstructionSets: DetectInstructionSets());
    }

    private static List<string> DetectInstructionSets()
    {
        var list = new List<string>();
        if (Sse42.IsSupported) list.Add("SSE4.2");
        if (Popcnt.IsSupported) list.Add("POPCNT");
        if (System.Runtime.Intrinsics.X86.Aes.IsSupported) list.Add("AES-NI");
        if (Avx.IsSupported) list.Add("AVX");
        if (Avx2.IsSupported) list.Add("AVX2");
        if (Fma.IsSupported) list.Add("FMA3");
        if (Bmi2.IsSupported) list.Add("BMI2");
        if (Avx512F.IsSupported) list.Add("AVX-512F");
        if (AdvSimd.IsSupported) list.Add("NEON");
        return list;
    }

    // ---------------- GPU ----------------
    private static List<GpuInfo> DetectGpus()
    {
        var registryVram = ReadDisplayDriverMemory();
        var rows = Query(Cimv2, "SELECT Name, PNPDeviceID, AdapterRAM, DriverVersion, DriverDate, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController");
        var list = new List<GpuInfo>();
        foreach (var r in rows)
        {
            var name = Str(r, "Name") ?? "Unknown GPU";
            long? memory = null;
            var exact = false;
            if (registryVram.TryGetValue(name, out var regMem)) { memory = regMem; exact = true; }
            else if (Long(r, "AdapterRAM") is long wmiMem and > 0) { memory = wmiMem; } // capped at 4 GB by WMI

            list.Add(new GpuInfo(
                Name: name,
                Vendor: VendorFromPnp(Str(r, "PNPDeviceID")),
                DedicatedMemoryBytes: memory,
                MemoryIsExact: exact,
                DriverVersion: Str(r, "DriverVersion"),
                DriverDate: CimDate(Str(r, "DriverDate")),
                ResolutionX: Int(r, "CurrentHorizontalResolution"),
                ResolutionY: Int(r, "CurrentVerticalResolution"),
                RefreshRateHz: Int(r, "CurrentRefreshRate")));
        }
        return list;
    }

    public static string VendorFromPnp(string? pnp)
    {
        if (pnp is null) return "Unknown";
        if (pnp.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)) return "NVIDIA";
        if (pnp.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase) || pnp.Contains("VEN_1022", StringComparison.OrdinalIgnoreCase)) return "AMD";
        if (pnp.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase)) return "Intel";
        if (pnp.Contains("VEN_1414", StringComparison.OrdinalIgnoreCase)) return "Microsoft";
        return "Other";
    }

    /// <summary>Exact dedicated VRAM per adapter name from the display class registry key.</summary>
    private static Dictionary<string, long> ReadDisplayDriverMemory()
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var cls = root.OpenSubKey(DisplayClassKey, false);
        if (cls is null) return result;
        foreach (var sub in cls.GetSubKeyNames())
        {
            if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
            try
            {
                using var k = cls.OpenSubKey(sub, false);
                if (k?.GetValue("DriverDesc") is not string desc) continue;
                long? mem = k.GetValue("HardwareInformation.qwMemorySize") switch
                {
                    long l => l,
                    byte[] { Length: >= 8 } b => BitConverter.ToInt64(b, 0),
                    _ => k.GetValue("HardwareInformation.MemorySize") switch
                    {
                        int i => (long)(uint)i,
                        byte[] { Length: >= 4 } b4 => BitConverter.ToUInt32(b4, 0),
                        _ => null
                    }
                };
                if (mem is > 0) result[desc] = mem.Value;
            }
            catch (System.Security.SecurityException) { /* some subkeys are protected */ }
        }
        return result;
    }

    // ---------------- Memory ----------------
    private static MemoryInfo DetectMemory()
    {
        var cs = Query(Cimv2, "SELECT TotalPhysicalMemory FROM Win32_ComputerSystem");
        var total = cs.Count > 0 ? Long(cs[0], "TotalPhysicalMemory") ?? 0 : 0;
        var modules = Query(Cimv2, "SELECT BankLabel, DeviceLocator, Capacity, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber FROM Win32_PhysicalMemory")
            .Select(r => new MemoryModuleInfo(
                // Some boards repeat DeviceLocator ("DIMM 1" twice); BankLabel tells the channels apart.
                Slot: string.Join(" ", new[] { Str(r, "BankLabel"), Str(r, "DeviceLocator") }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim())) is { Length: > 0 } slot ? slot : "?",
                CapacityBytes: Long(r, "Capacity") ?? 0,
                SpeedMts: Int(r, "Speed"),
                ConfiguredSpeedMts: Int(r, "ConfiguredClockSpeed"),
                Manufacturer: Str(r, "Manufacturer")?.Trim(),
                PartNumber: Str(r, "PartNumber")?.Trim()))
            .ToList();
        return new MemoryInfo(total, modules);
    }

    // ---------------- Board / BIOS ----------------
    private static BoardInfo DetectBoard()
    {
        var bb = Query(Cimv2, "SELECT Manufacturer, Product FROM Win32_BaseBoard");
        var bios = Query(Cimv2, "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
        return new BoardInfo(
            bb.Count > 0 ? Str(bb[0], "Manufacturer") : null,
            bb.Count > 0 ? Str(bb[0], "Product") : null,
            bios.Count > 0 ? Str(bios[0], "Manufacturer") : null,
            bios.Count > 0 ? Str(bios[0], "SMBIOSBIOSVersion") : null,
            bios.Count > 0 ? CimDate(Str(bios[0], "ReleaseDate")) : null);
    }

    // ---------------- Storage ----------------
    private static List<DiskInfo> DetectDisks()
    {
        var letters = new Dictionary<int, List<char>>();
        foreach (var p in Query(StorageNs, "SELECT DiskNumber, DriveLetter FROM MSFT_Partition"))
        {
            var disk = Int(p, "DiskNumber");
            var letter = p.GetValueOrDefault("DriveLetter") switch
            {
                char c => c,
                ushort u => (char)u,
                _ => '\0'
            };
            if (disk is null || letter == '\0' || !char.IsLetter(letter)) continue;
            if (!letters.TryGetValue(disk.Value, out var l)) letters[disk.Value] = l = [];
            l.Add(char.ToUpperInvariant(letter));
        }

        var list = new List<DiskInfo>();
        foreach (var r in Query(StorageNs, "SELECT DeviceId, FriendlyName, MediaType, BusType, Size, HealthStatus FROM MSFT_PhysicalDisk"))
        {
            var number = int.TryParse(Str(r, "DeviceId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1;
            list.Add(new DiskInfo(
                DeviceNumber: number,
                Name: Str(r, "FriendlyName") ?? "Disk",
                MediaType: Int(r, "MediaType") switch { 3 => DiskMediaType.Hdd, 4 => DiskMediaType.Ssd, 5 => DiskMediaType.Scm, _ => DiskMediaType.Unknown },
                BusType: Int(r, "BusType") switch
                {
                    1 => "SCSI", 3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA",
                    12 => "SD", 15 => "Virtual (file)", 16 => "Storage Spaces", 17 => "NVMe", var o => $"Other ({o})"
                },
                SizeBytes: Long(r, "Size") ?? 0,
                Health: Int(r, "HealthStatus") switch { 0 => L.T("Healthy"), 1 => L.T("Warning"), 2 => L.T("Unhealthy"), _ => L.T("Unknown") },
                DriveLetters: letters.TryGetValue(number, out var dl) ? dl : []));
        }
        return list.OrderBy(d => d.DeviceNumber).ToList();
    }

    // ---------------- OS ----------------
    private static OsInfo DetectOs()
    {
        var rows = Query(Cimv2, "SELECT Caption, Version, BuildNumber FROM Win32_OperatingSystem");
        if (rows.Count == 0) throw new InvalidOperationException("Win32_OperatingSystem returned no rows");
        return new OsInfo(Str(rows[0], "Caption")?.Trim() ?? "Windows", Str(rows[0], "Version") ?? "", Str(rows[0], "BuildNumber") ?? "");
    }

    // ---------------- helpers ----------------
    internal static List<Dictionary<string, object?>> Query(string ns, string wql)
    {
        using var searcher = new ManagementObjectSearcher(ns, wql);
        using var results = searcher.Get();
        var list = new List<Dictionary<string, object?>>();
        foreach (ManagementBaseObject o in results)
        {
            using (o)
            {
                var d = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in o.Properties) d[p.Name] = p.Value;
                list.Add(d);
            }
        }
        return list;
    }

    private static string? Str(Dictionary<string, object?> r, string k) =>
        r.TryGetValue(k, out var v) && v is not null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

    private static int? Int(Dictionary<string, object?> r, string k)
    {
        if (!r.TryGetValue(k, out var v) || v is null) return null;
        try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return null; }
    }

    private static long? Long(Dictionary<string, object?> r, string k)
    {
        if (!r.TryGetValue(k, out var v) || v is null) return null;
        try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { return null; }
    }

    /// <summary>Parses a CIM datetime ("yyyyMMddHHmmss.ffffff+UUU") to its date part.</summary>
    internal static DateTime? CimDate(string? s) =>
        s is { Length: >= 8 } && DateTime.TryParseExact(s[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : null;
}
