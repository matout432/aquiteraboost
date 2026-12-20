using Aquitera.GameBooster.Core.Localization;
using System.Diagnostics;
using Aquitera.GameBooster.Benchmark;
using Aquitera.GameBooster.Core.Logging;
using Aquitera.GameBooster.Core.Sessions;
using Aquitera.GameBooster.Database;
using Aquitera.GameBooster.Engine;
using Aquitera.GameBooster.Games;

namespace Aquitera.GameBooster.Tests;

/// <summary>
/// A real "game" for lifecycle tests: a copy of ping.exe placed in its own install folder and run for a few seconds.
/// The watcher sees it exactly as it would see a game executable.
/// </summary>
public sealed class FakeGameInstall : IDisposable
{
    private readonly TempDir _dir = new();
    public GameInstall Game { get; }
    public string Executable { get; }

    public FakeGameInstall()
    {
        var folder = Path.Combine(_dir.Path, "Fake Game");
        Directory.CreateDirectory(folder);
        Executable = Path.Combine(folder, "fakegame.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), Executable);
        Game = new GameInstall("Test", Guid.NewGuid().ToString("N"), "Fake Game", folder, Executable, null);
    }

    public Process Run(int seconds)
    {
        var psi = new ProcessStartInfo(Executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        psi.ArgumentList.Add("-n");
        psi.ArgumentList.Add((seconds + 1).ToString());
        psi.ArgumentList.Add("127.0.0.1");
        var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEndAsync();
        return p;
    }

    public void Dispose() => _dir.Dispose();
}

internal sealed class NullLogger : IAppLogger
{
    public List<string> Lines { get; } = [];
    public void Info(string message) { lock (Lines) Lines.Add(message); }
    public void Warn(string message) { lock (Lines) Lines.Add(message); }
    public void Error(string message, Exception? ex = null) { lock (Lines) Lines.Add($"{message} {ex?.Message}"); }
}

public class GameProcessWatcherTests
{
    [Fact]
    public void Detects_game_start_and_exit()
    {
        using var install = new FakeGameInstall();
        using var watcher = new GameProcessWatcher(() => [install.Game], TimeSpan.FromSeconds(1));
        var started = new List<string>();
        var exited = new List<string>();
        watcher.GameStarted += g => started.Add(g.UniqueId);
        watcher.GameExited += g => exited.Add(g.UniqueId);

        watcher.PollOnce();
        Assert.Empty(started);

        using var p = install.Run(2);
        watcher.PollOnce();
        Assert.Equal(new[] { install.Game.UniqueId }, started);
        Assert.True(watcher.IsGameProcess(install.Game.UniqueId, p.Id));
        Assert.False(watcher.IsGameProcess(install.Game.UniqueId, Environment.ProcessId));

        watcher.PollOnce(); // still running: no duplicate start event
        Assert.Single(started);

        Assert.True(p.WaitForExit(15000));
        watcher.PollOnce();
        Assert.Equal(new[] { install.Game.UniqueId }, exited);
        Assert.Empty(watcher.ProcessIds(install.Game.UniqueId));
    }

    [Fact]
    public void Never_matches_a_drive_root()
    {
        Assert.Null(GameProcessWatcher.NormalizeFolder(@"C:\"));
        Assert.Equal(@"D:\Games\X\", GameProcessWatcher.NormalizeFolder(@"D:\Games\X"));
    }
}

public class SessionStorageTests
{
    private static SessionConditions Conditions(string driver = "32.0.1") =>
        new("0.2.0", "GPU", driver, 1920, 1080, 240, "Balanced", "26100");

    [Fact]
    public void Upgrades_a_version_1_database_to_version_2()
    {
        using var dir = new TempDir();
        var db = new AquiteraDatabase(Path.Combine(dir.Path, "a.db"));
        Assert.Equal(1, db.Migrate(targetVersion: 1));
        new HistoryRepository(db).Record(new Core.History.HistoryEntry(DateTime.UtcNow, "x", "X", Core.History.HistoryAction.Applied, null, "kept"));

        Assert.Equal(2, db.Migrate());
        Assert.Single(new HistoryRepository(db).GetRecent(10)); // existing data survives the upgrade
        var id = new SessionRepository(db).Create("steam:1", "G", DateTime.UtcNow, Conditions(), []);
        Assert.True(id > 0);
    }

    [Fact]
    public void Session_round_trip_samples_and_cascade_delete()
    {
        using var dir = new TempDir();
        var db = new AquiteraDatabase(Path.Combine(dir.Path, "a.db"));
        db.Migrate();
        var repo = new SessionRepository(db);
        var start = new DateTime(2026, 12, 20, 20, 0, 0, DateTimeKind.Utc);

        var id = repo.Create("steam:730", "Counter-Strike 2", start, Conditions(), ["gaming.game-mode"]);
        repo.AddSamples(id, [new SessionSample(start.AddSeconds(1), 40, 90, 8_000_000_000, 6_000_000_000, 4.2, 238), new SessionSample(start.AddSeconds(2), null, null, 8_100_000_000, null, null, null)]);
        var frames = Monitoring.FrameStatistics.Compute(Enumerable.Repeat(4.0, 2000).ToArray());
        repo.Complete(id, start.AddMinutes(10), SessionStatus.Completed, new SessionSummary(frames, "ok", new SystemStatsSummary(2, 40, 40, 90, 90, 8_050_000_000, 6_000_000_000)));

        var s = repo.Get(id)!;
        Assert.Equal("Counter-Strike 2", s.GameName);
        Assert.Equal(SessionStatus.Completed, s.Status);
        Assert.Equal(TimeSpan.FromMinutes(10), s.Duration);
        Assert.Equal(new[] { "gaming.game-mode" }, s.ActiveOptimizations);
        Assert.Equal(250, s.Summary!.Frames!.AverageFps, 6);
        Assert.Equal("32.0.1", s.Conditions!.GpuDriver);

        var samples = repo.GetSamples(id);
        Assert.Equal(2, samples.Count);
        Assert.Null(samples[1].CpuPercent); // "not measured" stays null, never 0

        repo.Delete(id);
        Assert.Null(repo.Get(id));
        Assert.Empty(repo.GetSamples(id));
    }

    [Fact]
    public void Sessions_left_recording_by_a_crash_are_marked_interrupted()
    {
        using var dir = new TempDir();
        var db = new AquiteraDatabase(Path.Combine(dir.Path, "a.db"));
        db.Migrate();
        var repo = new SessionRepository(db);
        var start = DateTime.UtcNow.AddMinutes(-5);
        var id = repo.Create("steam:1", "G", start, Conditions(), []);
        repo.AddSamples(id, [new SessionSample(start.AddMinutes(3), 1, 1, 1, null, null, null)]);

        Assert.Equal(1, repo.CloseAbandoned());
        var s = repo.Get(id)!;
        Assert.Equal(SessionStatus.Interrupted, s.Status);
        Assert.Equal(start.AddMinutes(3), s.EndedUtc!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Equal(0, repo.CloseAbandoned());
    }
}

public class SessionRecorderTests
{
    [Fact]
    public void Records_a_full_session_lifecycle_without_presentmon()
    {
        using var dir = new TempDir();
        using var install = new FakeGameInstall();
        var db = new AquiteraDatabase(Path.Combine(dir.Path, "a.db"));
        db.Migrate();
        var repo = new SessionRepository(db);
        var log = new NullLogger();
        var ctx = new SessionRecorderContext
        {
            AppVersion = "test",
            Games = () => [install.Game],
            Hardware = () => null,
            ActiveOptimizations = () => ["gaming.game-mode"],
            PowerPlan = () => "Balanced",
            PresentMon = () => new PresentMonAvailability(null, "not installed in tests"),
            PollInterval = TimeSpan.FromMilliseconds(250),
            SampleInterval = TimeSpan.FromMilliseconds(250),
        };

        GamingSession? completed = null;
        using var done = new ManualResetEventSlim();
        using (var recorder = new GamingSessionRecorder(repo, ctx, log))
        {
            recorder.SessionCompleted += s => { completed = s; done.Set(); };
            recorder.Start();
            using var p = install.Run(3);
            Assert.True(SpinWait.SpinUntil(() => recorder.Status.GameName == "Fake Game", 5000), "session did not start");
            Assert.True(p.WaitForExit(15000));
            Assert.True(done.Wait(10000), "session did not complete: " + string.Join(" | ", log.Lines));
        }

        Assert.NotNull(completed);
        Assert.Equal(SessionStatus.Completed, completed!.Status);
        Assert.Equal(new[] { "gaming.game-mode" }, completed.ActiveOptimizations);
        Assert.Null(completed.Summary!.Frames);                       // no PresentMon: no invented FPS
        Assert.Contains("not installed in tests", completed.Summary.FrameCaptureStatus);
        Assert.True(completed.Summary.System.SampleCount >= 3);
        Assert.True(repo.GetSamples(completed.Id).Count >= 3);
        Assert.InRange(completed.Duration!.Value.TotalSeconds, 1.5, 15);
    }
}

public class SessionComparisonTests
{
    private static GamingSession Session(long id, DateTime start, double frameMs, int frames, string[] opts, string driver = "1", string game = "steam:730") =>
        new(id, game, "CS2", start, start.AddMinutes(5), SessionStatus.Completed,
            new SessionConditions("0.2.0", "GPU", driver, 1920, 1080, 240, "Balanced", "26100"), opts,
            new SessionSummary(Monitoring.FrameStatistics.Compute(Enumerable.Repeat(frameMs, frames).ToArray()), "ok",
                new SystemStatsSummary(300, 50, 80, 95, 99, 1, null)));

    private static readonly DateTime T0 = new(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Clear_improvement_is_reported_as_better_and_order_is_chronological()
    {
        var before = Session(1, T0, 5.0, 60_000, []);              // 200 FPS
        var after = Session(2, T0.AddDays(1), 4.5, 66_000, ["x"]);  // 222 FPS
        var c = SessionComparer.Compare(after, before);            // arguments in either order

        Assert.Same(before, c.Before);
        var avg = c.Metrics.Single(m => m.Name == "Average FPS");
        Assert.Equal(DeltaVerdict.Better, avg.Verdict);
        Assert.Equal(11.11, avg.DeltaPercent!.Value, 2);
        Assert.Equal(DeltaVerdict.Informational, c.Metrics.Single(m => m.Name == "Average GPU load").Verdict);
        Assert.Equal(new[] { "x" }, c.OptimizationsAdded);
        Assert.StartsWith($"Measured: Average FPS improved by {11.1.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture)}%", c.Summary);
    }

    [Fact]
    public void Small_differences_are_within_noise()
    {
        var c = SessionComparer.Compare(Session(1, T0, 5.0, 60_000, []), Session(2, T0.AddDays(1), 4.95, 60_600, []));
        Assert.Equal(DeltaVerdict.WithinNoise, c.Metrics[0].Verdict);
    }

    [Fact]
    public void Condition_changes_and_short_captures_raise_warnings()
    {
        var c = SessionComparer.Compare(Session(1, T0, 5.0, 500, [], driver: "1"), Session(2, T0.AddDays(1), 5.0, 60_000, [], driver: "2"));
        Assert.Contains(c.ConditionWarnings, w => w.Contains("graphics driver changed"));
        Assert.Contains(c.ConditionWarnings, w => w.Contains("lasted only"));
        Assert.Contains(c.ConditionWarnings, w => w.Contains("different lengths"));
        Assert.Contains(c.ConditionWarnings, w => w.Contains("same part of the game"));
    }

    [Fact]
    public void Missing_frame_data_is_never_turned_into_numbers()
    {
        var noFrames = Session(1, T0, 5, 1, []) with { Summary = new SessionSummary(null, "PresentMon missing", new SystemStatsSummary(10, 50, 60, null, null, 1, null)) };
        var c = SessionComparer.Compare(noFrames, Session(2, T0.AddDays(1), 5, 60_000, []));
        Assert.False(c.HasFrameData);
        Assert.Equal(DeltaVerdict.NotAvailable, c.Metrics[0].Verdict);
        Assert.StartsWith("No frame-rate comparison", c.Summary);
    }

    [Fact]
    public void Effect_of_an_optimization_is_flagged_when_other_changes_happened_too()
    {
        var sessions = new[]
        {
            Session(1, T0, 5.0, 60_000, []),
            Session(2, T0.AddDays(1), 4.5, 60_000, ["opt.a"]),
            Session(3, T0.AddDays(2), 4.4, 60_000, ["opt.a", "opt.b"]),
        };
        var a = Assert.Single(OptimizationEffectAnalyzer.Find(sessions, "opt.a"));
        Assert.Equal(1, a.Comparison.Before.Id);
        Assert.Equal(3, a.Comparison.After.Id);
        Assert.False(a.IsolatedChange); // opt.b was also added in between

        var b = Assert.Single(OptimizationEffectAnalyzer.Find(sessions, "opt.b"));
        Assert.Equal(2, b.Comparison.Before.Id);
        Assert.True(b.IsolatedChange);
        Assert.Empty(OptimizationEffectAnalyzer.Find(sessions, "opt.none"));
    }
}
