using Aquitera.GameBooster.Diagnostics;
using Aquitera.GameBooster.Games;
using Aquitera.GameBooster.Hardware;

namespace Aquitera.GameBooster.Tests;

public class DiagnosticsTests
{
    private const long Gb = 1024L * 1024 * 1024;

    private static HardwareSnapshot Snapshot(IReadOnlyList<MemoryModuleInfo> modules, IReadOnlyList<DiskInfo>? disks = null) =>
        new(DateTime.UtcNow, null, [], new MemoryInfo(modules.Sum(m => m.CapacityBytes), modules), null, disks ?? [], null, []);

    private static MemoryModuleInfo Module(string pn, int speed) => new("P0 CHANNEL A DIMM 1", 16 * Gb, speed, speed, "G.Skill", pn);

    [Theory]
    [InlineData("F4-3600C16-16GTZNC", 3600)]
    [InlineData("F5-6000J3038F16G", 6000)]
    [InlineData("CMK16GX4M2B3200C16", 3200)]
    [InlineData("CMK32GX5M2B6000C36", 6000)]
    [InlineData("KF436C16BB/8", 3600)]
    [InlineData("KF560C36BBE-16", 6000)]
    [InlineData("BL2K8G36C16U4B", 3600)]
    public void Decodes_rated_speed_from_known_part_numbers(string pn, int expected) =>
        Assert.Equal(expected, MemoryPartNumber.TryGetRatedSpeedMts(pn));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("M378A2K43CB1-CTD")] // Samsung OEM: no rated speed encoded in this form
    [InlineData("HMA82GU6CJR8N-VK")]
    public void Unknown_part_numbers_are_not_guessed(string? pn) => Assert.Null(MemoryPartNumber.TryGetRatedSpeedMts(pn));

    [Fact]
    public void Detects_memory_below_rated_speed()
    {
        var input = new DiagnosticsInput(Snapshot([Module("F4-3600C16-16GTZNC", 2133), Module("F4-3600C16-16GTZNC", 2133)]), [], [], 'C');
        var f = Assert.Single(FindingsEngine.Analyze(input));
        Assert.Equal("memory.below-rated-speed", f.Id);
        Assert.Equal(Confidence.High, f.Confidence);
        Assert.Contains(f.MeasuredFacts, s => s.Contains("3600") );
        Assert.Contains(f.MeasuredFacts, s => s.Contains("2133"));
    }

    [Fact]
    public void Memory_at_rated_speed_produces_no_finding()
    {
        var input = new DiagnosticsInput(Snapshot([Module("F4-3600C16-16GTZNC", 3600), Module("F4-3600C16-16GTZNC", 3600)]), [], [], 'C');
        Assert.Empty(FindingsEngine.Analyze(input));
    }

    [Fact]
    public void Single_module_is_flagged_with_medium_confidence()
    {
        var input = new DiagnosticsInput(Snapshot([Module("F4-3600C16-16GTZNC", 3600)]), [], [], 'C');
        var f = Assert.Single(FindingsEngine.Analyze(input));
        Assert.Equal("memory.single-module", f.Id);
        Assert.Equal(Confidence.Medium, f.Confidence);
    }

    [Fact]
    public void Low_system_drive_and_games_on_hdd_are_reported()
    {
        var disks = new List<DiskInfo>
        {
            new(0, "NVMe", DiskMediaType.Ssd, "NVMe", 500 * Gb, "Healthy", ['C']),
            new(1, "Old disk", DiskMediaType.Hdd, "SATA", 2000 * Gb, "Healthy", ['E']),
        };
        var games = new List<GameInstall>
        {
            new("Steam", "1", "Game A", @"E:\Steam\steamapps\common\A", null, 10 * Gb),
            new("Steam", "2", "Game B", @"C:\Steam\steamapps\common\B", null, 10 * Gb),
        };
        var drives = new List<DriveSpace> { new('C', 500 * Gb, 15 * Gb), new('E', 2000 * Gb, 1000 * Gb) };
        var input = new DiagnosticsInput(Snapshot([Module("X", 3200), Module("X", 3200)], disks), games, drives, 'C');

        var ids = FindingsEngine.Analyze(input).Select(f => f.Id).ToList();
        Assert.Contains("storage.system-drive-low", ids);
        Assert.Contains("storage.games-on-hdd", ids);
        Assert.Equal("storage.system-drive-low", ids[0]); // warnings sort before suggestions
    }

    [Fact]
    public void Reads_real_fixed_drives()
    {
        var drives = FindingsEngine.ReadFixedDrives();
        Assert.Contains(drives, d => d.Letter == char.ToUpperInvariant(Environment.SystemDirectory[0]) && d.TotalBytes > 0);
    }
}
