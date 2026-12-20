using Aquitera.GameBooster.Monitoring;
using Aquitera.GameBooster.Security;

namespace Aquitera.GameBooster.Tests;

public class FrameStatisticsTests
{
    [Fact]
    public void Constant_frame_times_give_identical_average_and_lows()
    {
        var s = FrameStatistics.Compute(Enumerable.Repeat(10.0, 1000).ToArray())!;
        Assert.Equal(100, s.AverageFps, 6);
        Assert.Equal(100, s.Low1PercentFps!.Value, 6);
        Assert.Equal(100, s.Low01PercentFps!.Value, 6);
        Assert.Equal(0, s.StutterCount);
        Assert.Equal(0, s.FrameTimeVariation, 9);
        Assert.Equal(10, s.DurationSeconds, 6);
    }

    [Fact]
    public void Slow_frames_drive_the_lows_and_stutter_count()
    {
        // 990 frames at 10 ms + 10 frames at 50 ms
        var frames = Enumerable.Repeat(10.0, 990).Concat(Enumerable.Repeat(50.0, 10)).ToArray();
        var s = FrameStatistics.Compute(frames)!;

        Assert.Equal(1000 * 1000.0 / (9900 + 500), s.AverageFps, 6);   // time-weighted: 96.15, not the mean of FPS
        Assert.Equal(1000 / 10.4, s.Low1PercentFps!.Value, 6);          // P99 interpolated between 10 and 50
        Assert.Equal(20, s.Low01PercentFps!.Value, 6);                  // P99.9 = 50 ms
        Assert.Equal(20, s.Low1PercentAverageFps!.Value, 6);            // slowest 1% = the ten 50 ms frames
        Assert.Equal(10, s.StutterCount);
        Assert.Equal(50, s.MaxFrameTimeMs);
    }

    [Fact]
    public void Lows_are_not_computed_from_too_few_frames()
    {
        var s = FrameStatistics.Compute(Enumerable.Repeat(16.6, 99).ToArray())!;
        Assert.Null(s.Low1PercentFps);
        Assert.Null(s.Low01PercentFps);
        Assert.Null(s.Low1PercentAverageFps);

        var s2 = FrameStatistics.Compute(Enumerable.Repeat(16.6, 500).ToArray())!;
        Assert.NotNull(s2.Low1PercentFps);
        Assert.Null(s2.Low01PercentFps);
    }

    [Fact]
    public void Invalid_frame_times_are_discarded()
    {
        Assert.Null(FrameStatistics.Compute([double.NaN, -1, 0, 20_000]));
        var s = FrameStatistics.Compute([10, 10, double.PositiveInfinity, 0])!;
        Assert.Equal(2, s.FrameCount);
    }

    [Fact]
    public void Percentile_interpolates_linearly()
    {
        double[] sorted = [1, 2, 3, 4, 5];
        Assert.Equal(3, FrameStatistics.Percentile(sorted, 50));
        Assert.Equal(4.6, FrameStatistics.Percentile(sorted, 90), 9);
        Assert.Equal(5, FrameStatistics.Percentile(sorted, 100));
    }
}

public class PresentMonParsingTests
{
    private const string V1Header =
        "Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,Dropped,TimeInSeconds,MsInPresentAPI,MsBetweenPresents,MsBetweenDisplayChange,MsUntilRenderComplete,MsUntilDisplayed";

    [Fact]
    public void Parses_v1_metric_rows()
    {
        var p = new PresentMonCsvParser();
        Assert.True(p.TryReadHeader(V1Header));
        var ev = p.ParseRow("cs2.exe,1234,0x1F2E3D,DXGI,0,512,1,Hardware: Independent Flip,0,12.5,0.12,4.167,4.170,1.2,3.4");
        Assert.NotNull(ev);
        Assert.Equal(1234, ev!.ProcessId);
        Assert.Equal("cs2.exe", ev.Application);
        Assert.Equal(4.167, ev.FrameTimeMs, 6);
        Assert.Equal(4.170, ev.DisplayedFrameTimeMs!.Value, 6);
        Assert.False(ev.Dropped);
    }

    [Fact]
    public void Accepts_v2_frame_time_column_and_na_values()
    {
        var p = new PresentMonCsvParser();
        Assert.True(p.TryReadHeader("Application,ProcessID,SwapChainAddress,PresentRuntime,CPUStartTime,FrameTime,CPUBusy,DisplayedTime"));
        var ev = p.ParseRow("game.exe,42,0xA,DXGI,1000.5,6.944,5.1,NA");
        Assert.Equal(6.944, ev!.FrameTimeMs, 6);
        Assert.Null(ev.DisplayedFrameTimeMs);
    }

    [Fact]
    public void Rejects_non_header_lines_and_malformed_rows()
    {
        var p = new PresentMonCsvParser();
        Assert.False(p.TryReadHeader("Started recording to stdout"));
        Assert.True(p.TryReadHeader(V1Header));
        Assert.Null(p.ParseRow("too,short"));
        Assert.Null(p.ParseRow("x.exe,notapid,0x1,DXGI,0,0,0,Composed,0,1,0,abc,0,0,0"));
        Assert.Null(p.ParseRow("x.exe,10,0x1,DXGI,0,0,0,Composed,0,1,0,0,0,0,0")); // zero frame time
    }

    [Fact]
    public void Collector_keeps_only_game_processes_and_reports_intervals()
    {
        var collector = new FrameCollector(pid => pid == 1234);
        collector.OnLine("noise before header");
        collector.OnLine(V1Header);
        collector.OnLine("cs2.exe,1234,0x1,DXGI,0,0,1,Hardware: Independent Flip,0,1.0,0,4,4,0,0");
        collector.OnLine("cs2.exe,1234,0x1,DXGI,0,0,1,Hardware: Independent Flip,0,1.0,0,6,6,0,0");
        collector.OnLine("chrome.exe,999,0x2,DXGI,0,0,0,Composed: Flip,0,1.0,0,16.6,16.6,0,0");

        Assert.True(collector.SawHeader);
        Assert.Equal(2, collector.FrameCount);
        Assert.Equal(5, collector.TakeIntervalAverageFrameTime()!.Value, 6);
        Assert.Null(collector.TakeIntervalAverageFrameTime()); // reset after each take
        Assert.Equal(200, collector.LiveFps!.Value, 6);
        Assert.Equal(new[] { 4.0, 6.0 }, collector.SnapshotFrameTimes());
    }

    /// <summary>
    /// Real output of PresentMon 2.6.1 (--output_stdout --no_console_stats --v1_metrics) captured on the test
    /// machine, process names anonymized. Guards against column order / casing changes between versions.
    /// </summary>
    [Fact]
    public void Parses_real_presentmon_2_6_1_output()
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "presentmon-2.6.1-v1-metrics.csv"));
        var collector = new FrameCollector(pid => pid == 1000);
        foreach (var line in lines) collector.OnLine(line);

        Assert.True(collector.SawHeader);
        Assert.Equal(0, collector.RowsRejected);   // every real row is understood
        Assert.Equal(61, collector.FrameCount);    // only the "game" process, not the other window
        var stats = FrameStatistics.Compute(collector.SnapshotFrameTimes())!;
        Assert.Equal(61 * 1000.0 / 1964.3096, stats.AverageFps, 6);
    }

    [Theory]
    [InlineData("PresentMon.exe", true)]
    [InlineData("PresentMon-2.3.0-x64.exe", true)]
    [InlineData("presentmon-1.10.0.exe", true)]
    [InlineData("PresentMonService.exe", false)]
    [InlineData("PresentMon-Setup.exe", false)]
    public void Recognises_console_executable_names(string name, bool expected) =>
        Assert.Equal(expected, PresentMonLocator.ConsoleExeName().IsMatch(name));

    [Fact]
    public void Capture_arguments_never_target_or_inject_into_the_game()
    {
        // ETW consumer only: no process injection flags, a named session that Aquitera can always stop.
        Assert.Contains("--output_stdout", PresentMonCapture.CaptureArguments);
        Assert.Contains("--no_console_stats", PresentMonCapture.CaptureArguments); // keep stdout pure CSV
        Assert.Contains("--stop_existing_session", PresentMonCapture.CaptureArguments);
        Assert.Contains(PresentMonCapture.SessionName, PresentMonCapture.CaptureArguments);
    }
}

public class SecurityTests
{
    [Fact]
    public void Microsoft_signed_binary_is_trusted()
    {
        var dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        var info = AuthenticodeVerifier.Verify(dotnet);
        Assert.True(info.IsTrusted, info.Status);
        Assert.Equal("Microsoft Corporation", info.Organization);
        Assert.False(string.IsNullOrEmpty(info.Signer));
    }

    [Fact]
    public void Unsigned_or_missing_files_are_not_trusted()
    {
        using var dir = new TempDir();
        var fake = Path.Combine(dir.Path, "PresentMon.exe");
        File.WriteAllBytes(fake, [0x4D, 0x5A, 0, 0, 1, 2, 3]);
        Assert.False(AuthenticodeVerifier.Verify(fake).IsTrusted);
        Assert.False(AuthenticodeVerifier.Verify(Path.Combine(dir.Path, "missing.exe")).IsTrusted);

        var located = PresentMonLocator.Locate(null, [dir.Path]);
        Assert.NotNull(located);
        Assert.False(located!.Signature.IsTrusted); // found, but would never be launched

        var named = Path.Combine(dir.Path, "PresentMon-2.6.1-x64.exe");
        File.Copy(fake, named);
        Assert.Equal("2.6.1", PresentMonLocator.VersionOf(named)); // no version resource: taken from the name
    }

    [Fact]
    public void Tampered_signed_binary_is_rejected()
    {
        using var dir = new TempDir();
        var copy = Path.Combine(dir.Path, "tool.exe");
        var dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        var bytes = File.ReadAllBytes(dotnet);
        bytes[bytes.Length / 3] ^= 0xFF; // flip one byte inside the signed image
        File.WriteAllBytes(copy, bytes);
        Assert.False(AuthenticodeVerifier.Verify(copy).IsTrusted);
    }

    [Fact]
    public void Privilege_checks_run()
    {
        var etw = Privileges.CanUseEtwTracing();
        Assert.Equal(Privileges.IsElevated() || Privileges.IsPerformanceLogUser(), etw);
    }
}
