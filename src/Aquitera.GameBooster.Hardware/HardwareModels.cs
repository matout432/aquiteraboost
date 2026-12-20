using Aquitera.GameBooster.Core.Localization;
namespace Aquitera.GameBooster.Hardware;

public sealed record CpuInfo(
    string Name,
    string Manufacturer,
    string Architecture,
    int PhysicalCores,
    int LogicalProcessors,
    int? MaxClockMhz,
    int? L2CacheKb,
    int? L3CacheKb,
    IReadOnlyList<string> InstructionSets);

public sealed record GpuInfo(
    string Name,
    string Vendor,
    long? DedicatedMemoryBytes,
    bool MemoryIsExact,
    string? DriverVersion,
    DateTime? DriverDate,
    int? ResolutionX,
    int? ResolutionY,
    int? RefreshRateHz);

public sealed record MemoryModuleInfo(
    string Slot,
    long CapacityBytes,
    int? SpeedMts,
    int? ConfiguredSpeedMts,
    string? Manufacturer,
    string? PartNumber)
{
    /// <summary>Rated speed decoded from the part number, or null if the format is unknown.</summary>
    public int? RatedSpeedFromPartNumber => MemoryPartNumber.TryGetRatedSpeedMts(PartNumber);

    /// <summary>Best available measurement of the speed the module runs at.</summary>
    public int? RunningSpeedMts => ConfiguredSpeedMts is > 0 ? ConfiguredSpeedMts : SpeedMts;
}

public sealed record MemoryInfo(long TotalBytes, IReadOnlyList<MemoryModuleInfo> Modules);

public sealed record BoardInfo(
    string? Manufacturer,
    string? Product,
    string? BiosVendor,
    string? BiosVersion,
    DateTime? BiosDate);

public enum DiskMediaType { Unknown, Hdd, Ssd, Scm }

public static class DiskMediaTypeExtensions
{
    public static string Display(this DiskMediaType t) => t switch
    {
        DiskMediaType.Hdd => "HDD",
        DiskMediaType.Ssd => "SSD",
        DiskMediaType.Scm => "SCM",
        _ => L.T("unknown type"),
    };
}

public sealed record DiskInfo(
    int DeviceNumber,
    string Name,
    DiskMediaType MediaType,
    string BusType,
    long SizeBytes,
    string Health,
    IReadOnlyList<char> DriveLetters);

public sealed record OsInfo(string Caption, string Version, string Build);

public sealed record HardwareSnapshot(
    DateTime CollectedUtc,
    CpuInfo? Cpu,
    IReadOnlyList<GpuInfo> Gpus,
    MemoryInfo? Memory,
    BoardInfo? Board,
    IReadOnlyList<DiskInfo> Disks,
    OsInfo? Os,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Media type of the physical disk that holds a drive letter, or Unknown.</summary>
    public DiskMediaType MediaTypeForDrive(char driveLetter)
    {
        var upper = char.ToUpperInvariant(driveLetter);
        foreach (var d in Disks)
            if (d.DriveLetters.Contains(upper)) return d.MediaType;
        return DiskMediaType.Unknown;
    }
}
