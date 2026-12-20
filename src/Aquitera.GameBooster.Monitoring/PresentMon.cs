using Aquitera.GameBooster.Core.Localization;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Aquitera.GameBooster.Security;

namespace Aquitera.GameBooster.Monitoring;

public sealed record PresentEvent(string Application, int ProcessId, string? SwapChain, double FrameTimeMs, double? DisplayedFrameTimeMs, bool? Dropped);

/// <summary>
/// Header-driven parser for PresentMon CSV. Accepts the 1.x metric names (MsBetweenPresents ...)
/// that PresentMon 2.x emits with --v1_metrics, and the 2.x names (FrameTime ...) as a fallback.
/// </summary>
public sealed class PresentMonCsvParser
{
    private static readonly string[] FrameTimeColumns = ["MsBetweenPresents", "FrameTime"];
    private static readonly string[] DisplayedColumns = ["MsBetweenDisplayChange", "DisplayedTime"];

    private int _app = -1, _pid = -1, _swap = -1, _frame = -1, _displayed = -1, _dropped = -1, _columnCount;

    public bool HasHeader { get; private set; }

    /// <summary>True if the line is a usable header (needs ProcessID and a frame-time column).</summary>
    public bool TryReadHeader(string line)
    {
        var cols = line.Split(',');
        int Find(params string[] names)
        {
            foreach (var name in names)
                for (var i = 0; i < cols.Length; i++)
                    if (string.Equals(cols[i].Trim(), name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        var pid = Find("ProcessID");
        var frame = Find(FrameTimeColumns);
        if (pid < 0 || frame < 0) return false;

        _pid = pid;
        _frame = frame;
        _app = Find("Application");
        _swap = Find("SwapChainAddress");
        _displayed = Find(DisplayedColumns);
        _dropped = Find("Dropped");
        _columnCount = cols.Length;
        HasHeader = true;
        return true;
    }

    public PresentEvent? ParseRow(string line)
    {
        if (!HasHeader) return null;
        var f = line.Split(',');
        if (f.Length < _columnCount) return null;
        if (!int.TryParse(f[_pid], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)) return null;
        if (!TryDouble(f[_frame], out var frame) || frame <= 0) return null;

        double? displayed = _displayed >= 0 && TryDouble(f[_displayed], out var d) ? d : null;
        bool? dropped = _dropped >= 0 ? f[_dropped].Trim() is "1" or "True" or "true" : null;
        return new PresentEvent(_app >= 0 ? f[_app] : "", pid, _swap >= 0 ? f[_swap] : null, frame, displayed, dropped);
    }

    private static bool TryDouble(string s, out double value) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
}

/// <summary>
/// Collects frame times for the processes of one game from a PresentMon CSV stream.
/// Thread-safe: lines arrive on PresentMon's output thread, readers are the sampler and the UI.
/// </summary>
public sealed class FrameCollector(Func<int, bool> includeProcess)
{
    private readonly object _gate = new();
    private readonly PresentMonCsvParser _parser = new();
    private readonly List<float> _frames = [];
    private readonly Queue<(long Timestamp, double FrameTimeMs)> _recent = new();
    private double _intervalSum;
    private int _intervalCount;

    public int RowsRejected { get; private set; }
    public bool SawHeader { get { lock (_gate) return _parser.HasHeader; } }
    public int FrameCount { get { lock (_gate) return _frames.Count; } }

    public void OnLine(string line)
    {
        lock (_gate)
        {
            if (!_parser.HasHeader) { _parser.TryReadHeader(line); return; }
            var ev = _parser.ParseRow(line);
            if (ev is null) { RowsRejected++; return; }
            if (!includeProcess(ev.ProcessId)) return;

            _frames.Add((float)ev.FrameTimeMs);
            _intervalSum += ev.FrameTimeMs;
            _intervalCount++;
            var now = Stopwatch.GetTimestamp();
            _recent.Enqueue((now, ev.FrameTimeMs));
            TrimRecent(now);
        }
    }

    /// <summary>FPS over frames received in the last second of wall-clock time, or null.</summary>
    public double? LiveFps
    {
        get
        {
            lock (_gate)
            {
                TrimRecent(Stopwatch.GetTimestamp());
                if (_recent.Count == 0) return null;
                var sum = _recent.Sum(r => r.FrameTimeMs);
                return sum > 0 ? _recent.Count * 1000.0 / sum : null;
            }
        }
    }

    /// <summary>Average frame time since the previous call (for per-second samples), then resets.</summary>
    public double? TakeIntervalAverageFrameTime()
    {
        lock (_gate)
        {
            double? avg = _intervalCount > 0 ? _intervalSum / _intervalCount : null;
            _intervalSum = 0;
            _intervalCount = 0;
            return avg;
        }
    }

    public double[] SnapshotFrameTimes()
    {
        lock (_gate) return _frames.Select(f => (double)f).ToArray();
    }

    private void TrimRecent(long now)
    {
        var limit = now - Stopwatch.Frequency;
        while (_recent.Count > 0 && _recent.Peek().Timestamp < limit) _recent.Dequeue();
    }
}

public sealed record PresentMonInfo(string Path, string? Version, SignatureInfo Signature);

public static partial class PresentMonLocator
{
    /// <summary>Configured path first, then PresentMon*.exe in the search folders. Null if none exists.</summary>
    public static PresentMonInfo? Locate(string? configuredPath, IEnumerable<string> searchFolders)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath)) return Inspect(configuredPath);
        foreach (var folder in searchFolders.Where(Directory.Exists))
        {
            var match = Directory.EnumerateFiles(folder, "PresentMon*.exe")
                .Where(f => ConsoleExeName().IsMatch(Path.GetFileName(f)))
                .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (match is not null) return Inspect(match);
        }
        return null;
    }

    /// <summary>PresentMon 2.6.1 ships without a version resource, so the release file name is used as fallback.</summary>
    public static PresentMonInfo Inspect(string path) =>
        new(path, VersionOf(path), AuthenticodeVerifier.Verify(path));

    public static string? VersionOf(string path)
    {
        var embedded = FileVersionInfo.GetVersionInfo(path).ProductVersion;
        if (!string.IsNullOrWhiteSpace(embedded)) return embedded.Trim();
        var m = VersionInName().Match(Path.GetFileName(path));
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex(@"-(\d+(?:\.\d+)+)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionInName();

    /// <summary>PresentMon.exe, PresentMon-2.3.0-x64.exe … but not PresentMonService.exe or the GUI installer.</summary>
    [GeneratedRegex(@"^PresentMon(-\d+(\.\d+)*)?(-x64)?\.exe$", RegexOptions.IgnoreCase)]
    public static partial Regex ConsoleExeName();
}

public sealed record CaptureResult(double[] FrameTimesMs, string? Error);

/// <summary>
/// Runs the PresentMon console app (ETW-based: no injection into the game) and streams its CSV output
/// into a <see cref="FrameCollector"/>. Captures all processes and keeps only the game's PIDs, so a
/// launcher that hands over to the real game executable is handled.
/// </summary>
public sealed class PresentMonCapture : IDisposable
{
    public const string SessionName = "AquiteraGameBooster";

    private readonly string _exePath;
    private readonly Process _process;
    private readonly StringBuilder _stderr = new();
    private bool _stopped;

    public FrameCollector Frames { get; }

    private PresentMonCapture(string exePath, Process process, FrameCollector frames)
    {
        _exePath = exePath;
        _process = process;
        Frames = frames;
    }

    public static IReadOnlyList<string> CaptureArguments { get; } =
        ["--output_stdout", "--no_console_stats", "--v1_metrics", "--stop_existing_session", "--session_name", SessionName];

    public bool HasExited => _process.HasExited;

    public string? EarlyExitError => _process.HasExited && !_stopped
        ? (L.F("PresentMon stopped unexpectedly (exit code {0}).", _process.ExitCode) + " " + StdErr()).Trim()
        : null;

    public static PresentMonCapture Start(string exePath, Func<int, bool> includeProcess)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in CaptureArguments) psi.ArgumentList.Add(a);

        var process = new Process { StartInfo = psi };
        var capture = new PresentMonCapture(exePath, process, new FrameCollector(includeProcess));
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) capture.Frames.OnLine(e.Data); };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (capture._stderr) { if (capture._stderr.Length < 4000) capture._stderr.AppendLine(e.Data); }
        };
        if (!process.Start()) throw new InvalidOperationException("PresentMon did not start");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return capture;
    }

    /// <summary>Stops the ETW session cleanly (PresentMon --terminate_existing_session), then collects the frames.</summary>
    public CaptureResult Stop()
    {
        string? error = EarlyExitError;
        _stopped = true;
        if (!_process.HasExited)
        {
            TerminateSession();
            if (!_process.WaitForExit(5000))
            {
                try { _process.Kill(); } catch (InvalidOperationException) { }
            }
        }
        _process.WaitForExit(); // flushes the asynchronous output readers
        return new CaptureResult(Frames.SnapshotFrameTimes(), error);
    }

    private void TerminateSession()
    {
        try
        {
            var psi = new ProcessStartInfo(_exePath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("--terminate_existing_session");
            psi.ArgumentList.Add("--session_name");
            psi.ArgumentList.Add(SessionName);
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private string StdErr()
    {
        lock (_stderr) return _stderr.ToString().Trim();
    }

    public void Dispose()
    {
        if (!_stopped) Stop();
        _process.Dispose();
    }
}
