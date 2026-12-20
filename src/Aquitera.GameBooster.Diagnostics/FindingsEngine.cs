using Aquitera.GameBooster.Games;
using Aquitera.GameBooster.Hardware;

namespace Aquitera.GameBooster.Diagnostics;

public enum FindingSeverity { Info, Suggestion, Warning }

public enum Confidence { Low, Medium, High }

/// <summary>
/// One diagnostic result. <see cref="MeasuredFacts"/> holds only values read from this PC;
/// <see cref="Recommendation"/> is advice; <see cref="Confidence"/> says how sure the rule is.
/// </summary>
public sealed record Finding(
    string Id,
    FindingSeverity Severity,
    string Title,
    IReadOnlyList<string> MeasuredFacts,
    string Recommendation,
    Confidence Confidence,
    string HowToVerify);

public sealed record DriveSpace(char Letter, long TotalBytes, long FreeBytes)
{
    public double FreeRatio => TotalBytes > 0 ? (double)FreeBytes / TotalBytes : 0;
}

public sealed record DiagnosticsInput(
    HardwareSnapshot? Hardware,
    IReadOnlyList<GameInstall> Games,
    IReadOnlyList<DriveSpace> Drives,
    char SystemDrive);

/// <summary>Rule-based analysis of collected data. Each rule only fires on measured evidence.</summary>
public static class FindingsEngine
{
    public static IReadOnlyList<Finding> Analyze(DiagnosticsInput input)
    {
        var findings = new List<Finding>();
        MemoryBelowRatedSpeed(input, findings);
        SingleMemoryModule(input, findings);
        LowSystemDriveSpace(input, findings);
        LowGameDriveSpace(input, findings);
        GamesOnHardDisk(input, findings);
        return findings.OrderByDescending(f => f.Severity).ThenByDescending(f => f.Confidence).ToList();
    }

    public static IReadOnlyList<DriveSpace> ReadFixedDrives()
    {
        var list = new List<DriveSpace>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType == DriveType.Fixed && d.IsReady && d.Name.Length > 0)
                    list.Add(new DriveSpace(char.ToUpperInvariant(d.Name[0]), d.TotalSize, d.AvailableFreeSpace));
            }
            catch (IOException) { /* drive vanished */ }
        }
        return list;
    }

    private static void MemoryBelowRatedSpeed(DiagnosticsInput input, List<Finding> findings)
    {
        var slow = input.Hardware?.Memory?.Modules
            .Where(m => m.RatedSpeedFromPartNumber is int rated && m.RunningSpeedMts is int running && running < rated - 100)
            .ToList();
        if (slow is not { Count: > 0 }) return;

        var first = slow[0];
        findings.Add(new Finding(
            "memory.below-rated-speed",
            FindingSeverity.Warning,
            "Memory runs well below its rated speed",
            [
                $"{slow.Count} module(s) with part number {first.PartNumber} are rated {first.RatedSpeedFromPartNumber} MT/s (decoded from the part number).",
                $"Windows reports them running at {first.RunningSpeedMts} MT/s.",
            ],
            "Enable the memory profile in your BIOS/UEFI (called XMP, DOCP or EXPO depending on the motherboard), then check stability. " +
            "Memory speed often matters in CPU-limited games, and on AMD Ryzen it also sets the Infinity Fabric clock. " +
            "Aquitera never changes BIOS settings: this step is yours.",
            Confidence.High,
            "Task Manager > Performance > Memory shows the running speed. After enabling the profile it should read the rated value."));
    }

    private static void SingleMemoryModule(DiagnosticsInput input, List<Finding> findings)
    {
        if (input.Hardware?.Memory?.Modules is not { Count: 1 } modules) return;
        findings.Add(new Finding(
            "memory.single-module",
            FindingSeverity.Suggestion,
            "Only one memory module detected",
            [$"One module detected: {modules[0].Slot}, {modules[0].CapacityBytes / (1024 * 1024 * 1024)} GB."],
            "A single module usually means single-channel memory, which halves memory bandwidth. A second identical module enables dual-channel. " +
            "Some laptops combine soldered memory with one slot, so check your model's specifications first.",
            Confidence.Medium,
            "Task Manager > Performance > Memory shows 'Slots used'. CPU-Z's Memory tab shows the channel mode."));
    }

    private static void LowSystemDriveSpace(DiagnosticsInput input, List<Finding> findings)
    {
        var sys = input.Drives.FirstOrDefault(d => d.Letter == char.ToUpperInvariant(input.SystemDrive));
        if (sys is null || (sys.FreeRatio >= 0.10 && sys.FreeBytes >= 20L * 1024 * 1024 * 1024)) return;
        findings.Add(new Finding(
            "storage.system-drive-low",
            FindingSeverity.Warning,
            $"Low free space on the system drive ({sys.Letter}:)",
            [$"{sys.Letter}: has {Gb(sys.FreeBytes)} free of {Gb(sys.TotalBytes)} ({sys.FreeRatio:P0})."],
            "Free some space with Settings > System > Storage > Cleanup recommendations. Windows Update, shader caches and the page file all need free space on this drive.",
            Confidence.High,
            "File Explorer > This PC shows free space per drive."));
    }

    private static void LowGameDriveSpace(DiagnosticsInput input, List<Finding> findings)
    {
        var gameDrives = input.Games.Select(g => g.DriveLetter).OfType<char>().Distinct().ToHashSet();
        foreach (var d in input.Drives.Where(d => gameDrives.Contains(d.Letter) && d.Letter != char.ToUpperInvariant(input.SystemDrive) && d.FreeRatio < 0.10))
        {
            findings.Add(new Finding(
                $"storage.game-drive-low.{d.Letter}",
                FindingSeverity.Suggestion,
                $"Game drive {d.Letter}: is almost full",
                [$"{d.Letter}: has {Gb(d.FreeBytes)} free of {Gb(d.TotalBytes)} ({d.FreeRatio:P0}).",
                 $"{input.Games.Count(g => g.DriveLetter == d.Letter)} installed game(s) are on this drive."],
                "Game updates are often downloaded and unpacked next to the game and can fail or slow down when space runs out. Keep 10-15% free.",
                Confidence.High,
                "File Explorer > This PC."));
        }
    }

    private static void GamesOnHardDisk(DiagnosticsInput input, List<Finding> findings)
    {
        if (input.Hardware is null) return;
        var onHdd = input.Games.Where(g => g.DriveLetter is char l && input.Hardware.MediaTypeForDrive(l) == DiskMediaType.Hdd).ToList();
        if (onHdd.Count == 0) return;
        findings.Add(new Finding(
            "storage.games-on-hdd",
            FindingSeverity.Suggestion,
            $"{onHdd.Count} game(s) installed on a hard disk",
            [string.Join(", ", onHdd.Take(5).Select(g => g.Name)) + (onHdd.Count > 5 ? $" and {onHdd.Count - 5} more" : "") + " are on a drive Windows reports as HDD."],
            "Moving them to an SSD usually shortens loading and reduces texture-streaming stutter. Use the launcher's own Move feature so it keeps track of the game.",
            Confidence.High,
            "Steam > Settings > Storage shows which drive each game is on."));
    }

    private static string Gb(long bytes) => $"{bytes / 1024d / 1024 / 1024:0.#} GB";
}
