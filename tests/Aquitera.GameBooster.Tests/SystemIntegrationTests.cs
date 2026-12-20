using Aquitera.GameBooster.Core.History;
using Aquitera.GameBooster.Database;
using Aquitera.GameBooster.Games;
using Aquitera.GameBooster.Hardware;
using Aquitera.GameBooster.Monitoring;
using Aquitera.GameBooster.Optimizer;

namespace Aquitera.GameBooster.Tests;

/// <summary>Read-only tests against the real machine (WMI, performance counters, power API).</summary>
public class HardwareAndMonitoringTests
{
    [Fact]
    public void Detects_real_cpu_memory_disks_and_os()
    {
        var snap = new WmiHardwareDetector().Detect();

        Assert.NotNull(snap.Cpu);
        Assert.False(string.IsNullOrWhiteSpace(snap.Cpu!.Name));
        Assert.True(snap.Cpu.PhysicalCores > 0);
        Assert.True(snap.Cpu.LogicalProcessors >= snap.Cpu.PhysicalCores);
        Assert.Equal(Environment.ProcessorCount, snap.Cpu.LogicalProcessors);
        Assert.NotNull(snap.Memory);
        Assert.True(snap.Memory!.TotalBytes > 512L * 1024 * 1024);
        Assert.NotEmpty(snap.Disks);
        Assert.Contains(snap.Disks, d => d.DriveLetters.Contains(char.ToUpperInvariant(Environment.SystemDirectory[0])));
        Assert.NotNull(snap.Os);
        Assert.NotEmpty(snap.Gpus);
    }

    [Fact]
    public void Monitor_reports_cpu_only_from_the_second_sample()
    {
        var monitor = new SystemMonitor();
        var first = monitor.Sample();
        Assert.Null(first.CpuPercent); // never a fake 0 on the first reading
        Thread.Sleep(600);
        var second = monitor.Sample();

        Assert.NotNull(second.CpuPercent);
        Assert.InRange(second.CpuPercent!.Value, 0, 100);
        Assert.Equal(Environment.ProcessorCount, second.PerCoreCpuPercent.Count);
        Assert.True(second.MemoryTotalBytes > 0);
        Assert.InRange(second.MemoryAvailableBytes, 1, second.MemoryTotalBytes);
        Assert.True(second.CommitUsedBytes > 0 && second.CommitUsedBytes <= second.CommitLimitBytes);
    }

    [Fact]
    public void Power_plan_is_readable_and_target_equal_to_current_is_at_target()
    {
        var current = NativePower.GetActiveScheme();
        Assert.NotEqual(Guid.Empty, current);
        Assert.NotNull(NativePower.GetFriendlyName(current));

        var change = new PowerPlanChange(current);
        Assert.True(change.IsAvailable(out _));
        Assert.True(change.IsAtTarget());
        Assert.Equal(current.ToString("D"), change.Capture().Value);
        Assert.Null(NativePower.GetFriendlyName(Guid.NewGuid()));
    }

    [Fact]
    public void Vendor_detection_from_pnp_id()
    {
        Assert.Equal("NVIDIA", WmiHardwareDetector.VendorFromPnp(@"PCI\VEN_10DE&DEV_2684"));
        Assert.Equal("AMD", WmiHardwareDetector.VendorFromPnp(@"PCI\VEN_1002&DEV_744C"));
        Assert.Equal("Intel", WmiHardwareDetector.VendorFromPnp(@"PCI\VEN_8086&DEV_56A0"));
    }
}

public class CatalogTests
{
    [Fact]
    public void Catalog_entries_are_complete_and_unique()
    {
        var catalog = OptimizationCatalog.CreateDefault();
        Assert.Equal(catalog.Count, catalog.Select(o => o.Id).Distinct().Count());
        foreach (var o in catalog)
        {
            Assert.NotEmpty(o.Changes);
            Assert.False(string.IsNullOrWhiteSpace(o.EstimatedImpact));
            Assert.Contains("Not measured", o.EstimatedImpact); // estimates must never pose as measurements
            Assert.False(string.IsNullOrWhiteSpace(o.Explanation));
            Assert.NotEmpty(o.Modes);
        }
    }

    [Fact]
    public void Safe_mode_contains_only_safe_non_admin_entries()
    {
        foreach (var o in OptimizationCatalog.CreateDefault().Where(o => o.Modes.Contains(Core.Optimization.OptimizationMode.Safe)))
        {
            Assert.Equal(Core.Optimization.RiskLevel.Safe, o.Risk);
            Assert.False(o.RequiresAdmin);
        }
    }

    [Fact]
    public void Catalog_state_can_be_read_on_this_machine()
    {
        foreach (var o in OptimizationCatalog.CreateDefault())
            foreach (var c in o.Changes)
            {
                if (!c.IsAvailable(out _)) continue;
                _ = c.IsAtTarget();
                Assert.False(string.IsNullOrEmpty(c.CurrentValueDisplay()));
            }
    }
}

public class DatabaseTests
{
    [Fact]
    public void Migration_creates_all_tables_and_is_idempotent()
    {
        using var dir = new TempDir();
        var db = new AquiteraDatabase(Path.Combine(dir.Path, "a.db"));

        Assert.Equal(AquiteraDatabase.LatestVersion, db.Migrate());
        Assert.Equal(AquiteraDatabase.LatestVersion, db.Migrate());

        var tables = db.GetTableNames();
        foreach (var t in new[] { "Hardware", "Games", "GameProfiles", "Optimizations", "OptimizationHistory", "Benchmarks",
                                  "GamingSessions", "MonitoringSamples", "Drivers", "UserSettings", "Backups", "Diagnostics", "SchemaVersion" })
            Assert.Contains(t, tables);
    }

    [Fact]
    public void History_round_trips_newest_first()
    {
        using var dir = new TempDir();
        var db = new AquiteraDatabase(Path.Combine(dir.Path, "a.db"));
        db.Migrate();
        var repo = new HistoryRepository(db);

        var t0 = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        repo.Record(new HistoryEntry(t0, "a", "A", HistoryAction.Applied, "j1", "x"));
        repo.Record(new HistoryEntry(t0.AddMinutes(1), "a", "A", HistoryAction.Restored, null, "y"));

        var recent = repo.GetRecent(10);
        Assert.Equal(2, recent.Count);
        Assert.Equal(HistoryAction.Restored, recent[0].Action);
        Assert.Null(recent[0].JournalId);
        Assert.Equal(t0, recent[1].TimestampUtc);
    }

    [Fact]
    public void Settings_upsert()
    {
        using var dir = new TempDir();
        var db = new AquiteraDatabase(Path.Combine(dir.Path, "a.db"));
        db.Migrate();
        var s = new SettingsRepository(db);
        Assert.Null(s.Get("theme"));
        s.Set("theme", "Dark");
        s.Set("theme", "Midnight");
        Assert.Equal("Midnight", s.Get("theme"));
    }
}

public class GameScannerTests
{
    [Fact]
    public void Parses_current_and_legacy_libraryfolders()
    {
        const string current = """
            "libraryfolders"
            {
                "0" { "path" "C:\\Program Files (x86)\\Steam" "label" "" "apps" { "730" "123" } }
                "1" { "path" "D:\\SteamLibrary" }
            }
            """;
        Assert.Equal(new[] { @"C:\Program Files (x86)\Steam", @"D:\SteamLibrary" },SteamLibraryScanner.ParseLibraryFolders(current));

        const string legacy = """
            "LibraryFolders"
            {
                "TimeNextStatsReport" "1"
                "ContentStatsID" "-1"
                "1" "E:\\Games\\Steam"
            }
            """;
        Assert.Equal(new[] { @"E:\Games\Steam" },SteamLibraryScanner.ParseLibraryFolders(legacy));
    }

    [Fact]
    public void Parses_app_manifest_and_skips_redistributables()
    {
        const string cs2 = """
            "AppState"
            {
                "appid"      "730"
                "name"       "Counter-Strike 2"
                "installdir" "Counter-Strike Global Offensive"
                "SizeOnDisk" "36541032611"
            }
            """;
        var game = SteamLibraryScanner.ParseAppManifest(cs2, @"D:\SteamLibrary\steamapps");
        Assert.NotNull(game);
        Assert.Equal("steam:730", game!.UniqueId);
        Assert.Equal(@"D:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive", game.InstallPath);
        Assert.Equal(36541032611L, game.SizeBytes);
        Assert.Equal('D', game.DriveLetter);

        const string redist = """ "AppState" { "appid" "228980" "name" "Steamworks Common Redistributables" "installdir" "Steamworks Shared" } """;
        Assert.Null(SteamLibraryScanner.ParseAppManifest(redist, @"C:\x"));
    }

    [Fact]
    public void Vdf_handles_escapes_comments_and_rejects_broken_input()
    {
        var doc = VdfParser.Parse("// comment\n\"a\" { \"k\" \"say \\\"hi\\\"\" }");
        Assert.Equal("say \"hi\"", doc.GetObject("a")!.GetString("k"));
        Assert.Throws<FormatException>(() => VdfParser.Parse("\"a\" { \"k\" \"v\""));
    }

    [Fact]
    public void Scans_steam_library_on_disk()
    {
        using var dir = new TempDir();
        var steamapps = Path.Combine(dir.Path, "steamapps");
        Directory.CreateDirectory(Path.Combine(steamapps, "common", "Game One"));
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_100.acf"),
            "\"AppState\" { \"appid\" \"100\" \"name\" \"Game One\" \"installdir\" \"Game One\" }");
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_200.acf"), "\"AppState\" { broken");

        var result = new SteamLibraryScanner(dir.Path).Scan();
        Assert.Equal("Game One", Assert.Single(result.Games).Name);
        Assert.Contains(result.Warnings, w => w.Contains("appmanifest_200.acf"));
    }

    [Fact]
    public void Parses_epic_manifest()
    {
        const string json = """
            { "DisplayName": "Fortnite", "AppName": "Fortnite", "InstallLocation": "C:\\Program Files\\Epic Games\\Fortnite",
              "LaunchExecutable": "FortniteGame/Binaries/Win64/FortniteLauncher.exe", "InstallSize": 1000, "bIsIncompleteInstall": false }
            """;
        var g = EpicLibraryScanner.ParseManifest(json);
        Assert.NotNull(g);
        Assert.Equal("epic games:Fortnite", g!.UniqueId);
        Assert.EndsWith("FortniteLauncher.exe", g.Executable);
        Assert.Null(EpicLibraryScanner.ParseManifest("""{ "AppName": "X", "InstallLocation": "C:\\X", "bIsIncompleteInstall": true }"""));
    }
}
