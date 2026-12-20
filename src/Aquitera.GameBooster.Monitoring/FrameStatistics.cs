using Aquitera.GameBooster.Core.Sessions;

namespace Aquitera.GameBooster.Monitoring;

/// <summary>Computes <see cref="FrameStatsSummary"/> from present-to-present frame times in milliseconds.</summary>
public static class FrameStatistics
{
    public const int MinFramesFor1PercentLow = 100;
    public const int MinFramesFor01PercentLow = 1000;

    /// <summary>Null when fewer than 2 valid frames. Frame times outside (0, 10 000) ms are discarded.</summary>
    public static FrameStatsSummary? Compute(IReadOnlyList<double> frameTimesMs)
    {
        var valid = frameTimesMs.Where(f => double.IsFinite(f) && f > 0 && f < 10_000).ToArray();
        if (valid.Length < 2) return null;

        var sorted = (double[])valid.Clone();
        Array.Sort(sorted);
        var n = valid.Length;
        var total = valid.Sum();
        var mean = total / n;
        var median = Percentile(sorted, 50);
        double? p99 = n >= MinFramesFor1PercentLow ? Percentile(sorted, 99) : null;
        double? p999 = n >= MinFramesFor01PercentLow ? Percentile(sorted, 99.9) : null;

        double? low1Avg = null;
        if (n >= MinFramesFor1PercentLow)
        {
            var k = Math.Max(1, n / 100);
            double worst = 0;
            for (var i = n - k; i < n; i++) worst += sorted[i];
            low1Avg = k * 1000.0 / worst;
        }

        var stutters = valid.Count(f => f > 2 * median && f - median >= 8);
        var variance = valid.Sum(f => (f - mean) * (f - mean)) / n;

        return new FrameStatsSummary(
            FrameCount: n,
            DurationSeconds: total / 1000,
            AverageFps: n * 1000.0 / total,
            Low1PercentFps: p99 is double a ? 1000 / a : null,
            Low01PercentFps: p999 is double b ? 1000 / b : null,
            Low1PercentAverageFps: low1Avg,
            MedianFrameTimeMs: median,
            P95FrameTimeMs: Percentile(sorted, 95),
            P99FrameTimeMs: p99,
            P999FrameTimeMs: p999,
            MaxFrameTimeMs: sorted[^1],
            StutterCount: stutters,
            FrameTimeVariation: Math.Sqrt(variance) / mean);
    }

    /// <summary>Linear interpolation between closest ranks (same as Excel PERCENTILE.INC).</summary>
    public static double Percentile(double[] sorted, double percent)
    {
        if (sorted.Length == 0) throw new ArgumentException("Empty sequence", nameof(sorted));
        if (sorted.Length == 1) return sorted[0];
        var rank = percent / 100 * (sorted.Length - 1);
        var lo = (int)Math.Floor(rank);
        var hi = Math.Min(lo + 1, sorted.Length - 1);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (rank - lo);
    }
}
