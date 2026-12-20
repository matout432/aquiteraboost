using Aquitera.GameBooster.Core.Localization;
using Aquitera.GameBooster.Core.Sessions;

namespace Aquitera.GameBooster.Benchmark;

public enum DeltaVerdict { Better, Worse, WithinNoise, Informational, NotAvailable }

public sealed record MetricDelta(string Name, string Unit, double? Before, double? After, double? DeltaPercent, DeltaVerdict Verdict);

public sealed record SessionComparison(
    GamingSession Before,
    GamingSession After,
    IReadOnlyList<MetricDelta> Metrics,
    IReadOnlyList<string> ConditionWarnings,
    IReadOnlyList<string> OptimizationsAdded,
    IReadOnlyList<string> OptimizationsRemoved,
    bool HasFrameData,
    string Summary);

/// <summary>
/// Compares two recorded sessions. Every number is measured; the warnings say why a difference may
/// not be caused by the optimizations (different scene, driver, resolution, too short…).
/// </summary>
public static class SessionComparer
{
    /// <summary>Run-to-run variation of the same scene is typically a few percent: smaller changes are not called better/worse.</summary>
    public const double NoiseThresholdPercent = 3.0;
    public const int MinFramesForReliableLows = 1000;
    public const double MinCaptureSeconds = 60;

    public static SessionComparison Compare(GamingSession a, GamingSession b)
    {
        var (before, after) = a.StartedUtc <= b.StartedUtc ? (a, b) : (b, a);
        var fb = before.Summary?.Frames;
        var fa = after.Summary?.Frames;
        var sb = before.Summary?.System;
        var sa = after.Summary?.System;

        var metrics = new List<MetricDelta>
        {
            Delta(L.T("Average FPS"), "FPS", fb?.AverageFps, fa?.AverageFps, higherIsBetter: true),
            Delta("1% low (99th percentile)", "FPS", fb?.Low1PercentFps, fa?.Low1PercentFps, higherIsBetter: true),
            Delta("0.1% low (99.9th percentile)", "FPS", fb?.Low01PercentFps, fa?.Low01PercentFps, higherIsBetter: true),
            Delta(L.T("99th percentile frame time"), "ms", fb?.P99FrameTimeMs, fa?.P99FrameTimeMs, higherIsBetter: false),
            Delta(L.T("Stutters per minute"), "/min", fb?.StuttersPerMinute, fa?.StuttersPerMinute, higherIsBetter: false),
            Delta(L.T("Frame time variation"), "%", fb?.FrameTimeVariation * 100, fa?.FrameTimeVariation * 100, higherIsBetter: false),
            Delta(L.T("Average CPU load"), "%", sb?.AverageCpuPercent, sa?.AverageCpuPercent, higherIsBetter: null),
            Delta(L.T("Average GPU load"), "%", sb?.AverageGpuPercent, sa?.AverageGpuPercent, higherIsBetter: null),
        };

        var warnings = new List<string>();
        if (before.GameUniqueId != after.GameUniqueId)
            warnings.Add(L.F("Different games ({0} vs {1}): the numbers are not comparable.", before.GameName, after.GameName));
        if (fb is null || fa is null)
            warnings.Add(L.T("At least one session has no frame data (PresentMon was not available): only system load can be compared."));
        foreach (var (s, label) in new[] { (before, L.T("The first capture")), (after, L.T("The second capture")) })
        {
            var f = s.Summary?.Frames;
            if (f is null) continue;
            if (f.DurationSeconds < MinCaptureSeconds)
                warnings.Add(L.F("{0} lasted only {1:0} s; use at least {2:0} s of gameplay.", label, f.DurationSeconds, MinCaptureSeconds));
            if (f.FrameCount < MinFramesForReliableLows)
                warnings.Add(L.F("{0} has {1} frames; 0.1% lows need at least {2}.", label, f.FrameCount, MinFramesForReliableLows));
        }
        if (fb is not null && fa is not null)
        {
            var ratio = Math.Max(fb.DurationSeconds, fa.DurationSeconds) / Math.Max(1, Math.Min(fb.DurationSeconds, fa.DurationSeconds));
            if (ratio > 2)
                warnings.Add(L.T("The captures have very different lengths, so they probably cover different scenes."));
        }

        var cb = before.Conditions;
        var ca = after.Conditions;
        if (cb is not null && ca is not null)
        {
            if (cb.GpuDriver != ca.GpuDriver) warnings.Add(L.F("The graphics driver changed ({0} → {1}).", cb.GpuDriver, ca.GpuDriver));
            if (cb.DesktopResolutionX != ca.DesktopResolutionX || cb.DesktopResolutionY != ca.DesktopResolutionY || cb.DesktopRefreshHz != ca.DesktopRefreshHz)
                warnings.Add(L.F("The display mode changed ({0}×{1} @ {2} Hz → {3}×{4} @ {5} Hz).", cb.DesktopResolutionX, cb.DesktopResolutionY, cb.DesktopRefreshHz, ca.DesktopResolutionX, ca.DesktopResolutionY, ca.DesktopRefreshHz));
            if (cb.PowerPlan != ca.PowerPlan) warnings.Add(L.F("The power plan changed ({0} → {1}).", cb.PowerPlan, ca.PowerPlan));
            if (cb.OsBuild != ca.OsBuild) warnings.Add(L.F("Windows was updated (build {0} → {1}).", cb.OsBuild, ca.OsBuild));
        }
        warnings.Add(L.T("Aquitera cannot tell whether the same part of the game was played. For a fair test, replay the same scene (a built-in benchmark or the same route) for the same duration."));

        var added = after.ActiveOptimizations.Except(before.ActiveOptimizations).ToList();
        var removed = before.ActiveOptimizations.Except(after.ActiveOptimizations).ToList();
        return new SessionComparison(before, after, metrics, warnings, added, removed, fb is not null && fa is not null,
            BuildSummary(metrics, fb is not null && fa is not null));
    }

    private static MetricDelta Delta(string name, string unit, double? before, double? after, bool? higherIsBetter)
    {
        if (before is not double b || after is not double a)
            return new MetricDelta(name, unit, before, after, null, DeltaVerdict.NotAvailable);
        double? pct = Math.Abs(b) > 1e-9 ? (a - b) / Math.Abs(b) * 100 : null;
        var verdict = higherIsBetter is null ? DeltaVerdict.Informational
            : pct is null || Math.Abs(pct.Value) < NoiseThresholdPercent ? DeltaVerdict.WithinNoise
            : (pct > 0) == higherIsBetter ? DeltaVerdict.Better : DeltaVerdict.Worse;
        return new MetricDelta(name, unit, b, a, pct, verdict);
    }

    private static string BuildSummary(IReadOnlyList<MetricDelta> metrics, bool hasFrames)
    {
        if (!hasFrames) return L.T("No frame-rate comparison possible: capture FPS with PresentMon in both sessions.");
        var avg = metrics[0];
        var low = metrics[1];
        // The UI text is English: format numbers invariantly so a French Windows doesn't print "11,1%".
        string Describe(MetricDelta m) => m.Verdict switch
        {
            DeltaVerdict.Better => L.F("{0} improved by {1:0.0}%", m.Name, Math.Abs(m.DeltaPercent!.Value)),
            DeltaVerdict.Worse => L.F("{0} dropped by {1:0.0}%", m.Name, Math.Abs(m.DeltaPercent!.Value)),
            DeltaVerdict.WithinNoise => L.F("{0} is unchanged within normal variation ({1:+0.0;-0.0}%)", m.Name, m.DeltaPercent),
            _ => L.F("{0}: not available", m.Name),
        };
        return $"Measured: {Describe(avg)}; {Describe(low)}.";
    }
}

public sealed record MeasuredEffect(string OptimizationId, string GameName, SessionComparison Comparison, bool IsolatedChange);

/// <summary>
/// Closes the loop "estimate → measured result": for each game, compares the latest session recorded
/// with an optimization active against the latest earlier session recorded without it.
/// </summary>
public static class OptimizationEffectAnalyzer
{
    public static IReadOnlyList<MeasuredEffect> Find(IReadOnlyList<GamingSession> sessions, string optimizationId)
    {
        var effects = new List<MeasuredEffect>();
        foreach (var game in sessions.Where(s => s.Status == SessionStatus.Completed && s.Summary?.Frames is not null)
                                     .GroupBy(s => s.GameUniqueId))
        {
            var ordered = game.OrderBy(s => s.StartedUtc).ToList();
            var after = ordered.LastOrDefault(s => s.ActiveOptimizations.Contains(optimizationId));
            if (after is null) continue;
            var before = ordered.LastOrDefault(s => s.StartedUtc < after.StartedUtc && !s.ActiveOptimizations.Contains(optimizationId));
            if (before is null) continue;

            var comparison = SessionComparer.Compare(before, after);
            var isolated = comparison.OptimizationsAdded.SequenceEqual(new[] { optimizationId }) && comparison.OptimizationsRemoved.Count == 0;
            effects.Add(new MeasuredEffect(optimizationId, after.GameName, comparison, isolated));
        }
        return effects;
    }
}
