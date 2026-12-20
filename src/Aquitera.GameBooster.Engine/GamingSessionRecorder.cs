using Aquitera.GameBooster.Core.Localization;
using Aquitera.GameBooster.Core.Logging;
using Aquitera.GameBooster.Core.Sessions;
using Aquitera.GameBooster.Database;
using Aquitera.GameBooster.Games;
using Aquitera.GameBooster.Hardware;
using Aquitera.GameBooster.Monitoring;

namespace Aquitera.GameBooster.Engine;

/// <summary>Path of a PresentMon that may be launched, or null with the reason it can't.</summary>
public sealed record PresentMonAvailability(string? Path, string Reason);

public sealed record RecorderStatus(
    bool Watching,
    string? GameName,
    DateTime? StartedUtc,
    double? LiveFps,
    int FramesCaptured,
    string FrameCapture);

/// <summary>Everything the recorder needs from the rest of the app, as functions so it stays testable.</summary>
public sealed class SessionRecorderContext
{
    public required string AppVersion { get; init; }
    public required Func<IReadOnlyList<GameInstall>> Games { get; init; }
    public required Func<HardwareSnapshot?> Hardware { get; init; }
    public required Func<IReadOnlyList<string>> ActiveOptimizations { get; init; }
    public required Func<string?> PowerPlan { get; init; }
    public required Func<PresentMonAvailability> PresentMon { get; init; }
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan SampleInterval { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Automatic gaming sessions: when an installed game starts, open a session, sample system load every
/// second and (if available) capture frame times with PresentMon; when it exits, compute statistics and
/// store the session. One game is recorded at a time. Idle cost: one process-list call per poll interval.
/// </summary>
public sealed class GamingSessionRecorder : IDisposable
{
    private const int FlushEvery = 5;

    private readonly SessionRepository _repo;
    private readonly SessionRecorderContext _ctx;
    private readonly IAppLogger _log;
    private readonly GameProcessWatcher _watcher;
    private readonly object _gate = new();
    private ActiveSession? _active;
    private int _sampling;

    public GamingSessionRecorder(SessionRepository repo, SessionRecorderContext ctx, IAppLogger log)
    {
        _repo = repo;
        _ctx = ctx;
        _log = log;
        _watcher = new GameProcessWatcher(ctx.Games, ctx.PollInterval);
        _watcher.GameStarted += OnGameStarted;
        _watcher.GameExited += g => Finish(g.UniqueId, null);
        _watcher.PollFailed += ex => _log.Error("Game process poll failed", ex);
    }

    public event Action<RecorderStatus>? StatusChanged;
    public event Action<GamingSession>? SessionCompleted;

    public bool IsWatching => _watcher.IsRunning;

    public RecorderStatus Status
    {
        get
        {
            lock (_gate)
            {
                if (_active is null)
                    return new RecorderStatus(IsWatching, null, null, null, 0, IsWatching ? L.T("Waiting for a game to start.") : L.T("Automatic recording is off."));
                return new RecorderStatus(true, _active.Game.Name, _active.StartedUtc, _active.Capture?.Frames.LiveFps,
                    _active.Capture?.Frames.FrameCount ?? 0, _active.CaptureStatus);
            }
        }
    }

    public void Start()
    {
        _watcher.Start();
        RaiseStatus();
    }

    /// <summary>Stops watching; a session in progress is finished and saved.</summary>
    public void Stop()
    {
        _watcher.Stop();
        string? id;
        lock (_gate) id = _active?.Game.UniqueId;
        if (id is not null) Finish(id, L.T("Session ended because recording was stopped or Aquitera closed."));
        RaiseStatus();
    }

    /// <summary>Runs one detection pass immediately (used by tests and right after Start).</summary>
    public void PollNow() => _watcher.PollOnce();

    private void OnGameStarted(GameInstall game)
    {
        lock (_gate)
        {
            if (_active is not null)
            {
                _log.Info($"{game.Name} started while {_active.Game.Name} is being recorded; only one game is recorded at a time.");
                return;
            }

            var hw = SafeGet(_ctx.Hardware);
            var gpu = hw?.Gpus.FirstOrDefault(g => g.ResolutionX is not null) ?? hw?.Gpus.FirstOrDefault();
            var conditions = new SessionConditions(_ctx.AppVersion, gpu?.Name, gpu?.DriverVersion,
                gpu?.ResolutionX, gpu?.ResolutionY, gpu?.RefreshRateHz, SafeGet(_ctx.PowerPlan), hw?.Os?.Build);
            var optimizations = SafeGet(_ctx.ActiveOptimizations) ?? [];
            var started = DateTime.UtcNow;
            var id = _repo.Create(game.UniqueId, game.Name, started, conditions, optimizations);

            var active = new ActiveSession(game, id, started);
            var pm = SafeGet(_ctx.PresentMon) ?? new PresentMonAvailability(null, L.T("PresentMon status unknown."));
            if (pm.Path is null)
            {
                active.CaptureStatus = L.F("FPS not captured: {0}", pm.Reason);
            }
            else
            {
                try
                {
                    active.Capture = PresentMonCapture.Start(pm.Path, pid => _watcher.IsGameProcess(game.UniqueId, pid));
                    active.CaptureStatus = L.T("Capturing frames with PresentMon.");
                }
                catch (Exception ex)
                {
                    active.CaptureStatus = L.F("FPS not captured: PresentMon could not start ({0}).", ex.Message);
                    _log.Error("PresentMon start failed", ex);
                }
            }

            active.Timer = new Timer(_ => Sample(), null, _ctx.SampleInterval, _ctx.SampleInterval);
            _active = active;
            _log.Info($"Session {id} started: {game.Name}. {active.CaptureStatus}");
        }
        RaiseStatus();
    }

    private void Sample()
    {
        if (Interlocked.Exchange(ref _sampling, 1) == 1) return;
        try
        {
            lock (_gate)
            {
                var a = _active;
                if (a is null) return;
                var s = a.Monitor.Sample();
                var frameTime = a.Capture?.Frames.TakeIntervalAverageFrameTime();
                var sample = new SessionSample(s.TimestampUtc, s.CpuPercent, s.GpuPercent, s.MemoryUsedBytes, s.VramUsedBytes,
                    frameTime, frameTime is > 0 ? 1000 / frameTime : null);
                a.All.Add(sample);
                a.Pending.Add(sample);
                if (a.Pending.Count >= FlushEvery) Flush(a);

                if (a.Capture?.EarlyExitError is { } err && !a.CaptureFailed)
                {
                    a.CaptureFailed = true;
                    a.CaptureStatus = L.F("FPS capture stopped: {0}", err);
                    _log.Warn(a.CaptureStatus);
                }
            }
            RaiseStatus();
        }
        catch (Exception ex)
        {
            _log.Error("Session sample failed", ex);
        }
        finally { Volatile.Write(ref _sampling, 0); }
    }

    private void Finish(string gameUniqueId, string? note)
    {
        GamingSession? completed = null;
        lock (_gate)
        {
            var a = _active;
            if (a is null || a.Game.UniqueId != gameUniqueId) return;
            _active = null;
            a.Timer?.Dispose();

            FrameStatsSummary? frames = null;
            var status = a.CaptureStatus;
            if (a.Capture is not null)
            {
                try
                {
                    var result = a.Capture.Stop();
                    frames = FrameStatistics.Compute(result.FrameTimesMs);
                    status = result.Error is not null ? L.F("FPS capture incomplete: {0}", result.Error)
                        : frames is null ? L.T("No frames were captured for this game (it may have stayed in a launcher, or PresentMon could not see its presentation).")
                        : L.F("{0:N0} frames captured with PresentMon.", frames.FrameCount);
                }
                catch (Exception ex)
                {
                    status = L.F("FPS capture failed while stopping: {0}", ex.Message);
                    _log.Error("PresentMon stop failed", ex);
                }
                finally { a.Capture.Dispose(); }
            }
            if (note is not null) status = $"{status} {note}";

            try
            {
                Flush(a);
                var summary = new SessionSummary(frames, status, Summarize(a.All));
                var ended = DateTime.UtcNow;
                _repo.Complete(a.Id, ended, SessionStatus.Completed, summary);
                completed = _repo.Get(a.Id);
                _log.Info($"Session {a.Id} completed: {a.Game.Name}, {(ended - a.StartedUtc).TotalMinutes:0.0} min. {status}");
            }
            catch (Exception ex)
            {
                _log.Error($"Could not save session {a.Id}", ex);
            }
        }
        RaiseStatus();
        if (completed is not null) SessionCompleted?.Invoke(completed);
    }

    private void Flush(ActiveSession a)
    {
        if (a.Pending.Count == 0) return;
        try { _repo.AddSamples(a.Id, a.Pending); a.Pending.Clear(); }
        catch (Exception ex) { _log.Error("Could not write session samples", ex); } // kept in memory, retried next flush
    }

    internal static SystemStatsSummary Summarize(IReadOnlyList<SessionSample> samples)
    {
        static double? Avg(IEnumerable<double?> v) { var l = v.OfType<double>().ToList(); return l.Count > 0 ? l.Average() : null; }
        static double? Max(IEnumerable<double?> v) { var l = v.OfType<double>().ToList(); return l.Count > 0 ? l.Max() : null; }
        return new SystemStatsSummary(
            samples.Count,
            Avg(samples.Select(s => s.CpuPercent)), Max(samples.Select(s => s.CpuPercent)),
            Avg(samples.Select(s => s.GpuPercent)), Max(samples.Select(s => s.GpuPercent)),
            samples.Count > 0 ? (long)samples.Average(s => s.MemoryUsedBytes) : null,
            samples.Select(s => s.VramUsedBytes).OfType<long>().DefaultIfEmpty().Max() is var v and > 0 ? v : null);
    }

    private T? SafeGet<T>(Func<T> f) where T : class?
    {
        try { return f(); }
        catch (Exception ex) { _log.Error("Session context lookup failed", ex); return null; }
    }

    private void RaiseStatus()
    {
        try { StatusChanged?.Invoke(Status); }
        catch (Exception ex) { _log.Error("Recorder status handler failed", ex); }
    }

    public void Dispose()
    {
        Stop();
        _watcher.Dispose();
    }

    private sealed class ActiveSession(GameInstall game, long id, DateTime startedUtc)
    {
        public GameInstall Game { get; } = game;
        public long Id { get; } = id;
        public DateTime StartedUtc { get; } = startedUtc;
        public SystemMonitor Monitor { get; } = new();
        public PresentMonCapture? Capture { get; set; }
        public string CaptureStatus { get; set; } = "";
        public bool CaptureFailed { get; set; }
        public Timer? Timer { get; set; }
        public List<SessionSample> All { get; } = [];
        public List<SessionSample> Pending { get; } = [];
    }
}
