namespace Aquitera.GameBooster.Core.Sessions;

/// <summary>
/// Frame-time statistics of one capture. Definitions (documented in ARCHITECTURE.md):
/// - AverageFps = frames / total time (time-weighted, not the mean of instantaneous FPS).
/// - Low1PercentFps = 1000 / 99th-percentile frame time (null below 100 frames).
/// - Low01PercentFps = 1000 / 99.9th-percentile frame time (null below 1000 frames).
/// - Low1PercentAverageFps = FPS over the slowest 1% of frames (alternative convention, null below 100 frames).
/// - StutterCount = frames longer than 2x the median AND at least 8 ms longer than the median.
/// - FrameTimeVariation = standard deviation / mean of frame times (lower = smoother).
/// </summary>
public sealed record FrameStatsSummary(
    int FrameCount,
    double DurationSeconds,
    double AverageFps,
    double? Low1PercentFps,
    double? Low01PercentFps,
    double? Low1PercentAverageFps,
    double MedianFrameTimeMs,
    double P95FrameTimeMs,
    double? P99FrameTimeMs,
    double? P999FrameTimeMs,
    double MaxFrameTimeMs,
    int StutterCount,
    double FrameTimeVariation)
{
    public double StuttersPerMinute => DurationSeconds > 0 ? StutterCount / (DurationSeconds / 60) : 0;
}

public sealed record SystemStatsSummary(
    int SampleCount,
    double? AverageCpuPercent,
    double? MaxCpuPercent,
    double? AverageGpuPercent,
    double? MaxGpuPercent,
    long? AverageMemoryUsedBytes,
    long? MaxVramUsedBytes);

/// <summary>Conditions recorded at session start, used to warn when two sessions are not comparable.</summary>
public sealed record SessionConditions(
    string AppVersion,
    string? GpuName,
    string? GpuDriver,
    int? DesktopResolutionX,
    int? DesktopResolutionY,
    int? DesktopRefreshHz,
    string? PowerPlan,
    string? OsBuild);

public sealed record SessionSummary(FrameStatsSummary? Frames, string FrameCaptureStatus, SystemStatsSummary System);

public static class SessionStatus
{
    public const string Recording = "Recording";
    public const string Completed = "Completed";
    public const string Interrupted = "Interrupted";
}

public sealed record GamingSession(
    long Id,
    string GameUniqueId,
    string GameName,
    DateTime StartedUtc,
    DateTime? EndedUtc,
    string Status,
    SessionConditions? Conditions,
    IReadOnlyList<string> ActiveOptimizations,
    SessionSummary? Summary)
{
    public TimeSpan? Duration => EndedUtc - StartedUtc;
}

/// <summary>One per-second sample stored during a session. Null = not measured.</summary>
public sealed record SessionSample(
    DateTime TimestampUtc,
    double? CpuPercent,
    double? GpuPercent,
    long MemoryUsedBytes,
    long? VramUsedBytes,
    double? FrameTimeMs,
    double? Fps);
