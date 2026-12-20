# Architecture

## Modules and dependencies

```
                    ┌──────────────────────────────┐
                    │ Aquitera.GameBooster.UI      │  WPF, MVVM (CommunityToolkit.Mvvm)
                    │ AppServices = composition    │
                    └──────────────┬───────────────┘
        ┌──────────┬───────────┬───┴──────┬────────────┬────────────┬─────────────┐
   Hardware   Monitoring     Games    Optimizer     Backup      Database    Diagnostics
        │          │           │          │            │           │        (Hardware, Games)
        └──────────┴───────────┴──────────┴─────┬──────┴───────────┘
                                         Aquitera.GameBooster.Core
                       (contracts: ISettingChange, ISnapshotRestorer, OptimizationDefinition,
                        SettingSnapshot, IOptimizationHistory, IAppLogger)
```

Added in 0.2:
- **Security** (Authenticode, ETW privileges) ← used by Monitoring.
- **Engine** (session recorder) → Monitoring, Games, Database, Hardware.
- **Benchmark** (session comparison, measured effects) → Core only.

Rules:
- Modules depend only on **Core** (Diagnostics also reads Hardware and Games models; Engine orchestrates the measurement modules). No module references the UI.
- **Backup does not know any concrete change type.** It receives an `ISnapshotRestorer`, so new change types
  (services, scheduled tasks, NIC properties…) only need code in the Optimizer.
- The UI never touches the registry, WMI or files directly; it calls modules through `AppServices`.

## The change pipeline (top priority of the spec)

```
Evaluate ──► Capture all originals ──► Save journal (InProgress, flushed, atomic rename)
                     │ fail: nothing changed            │
                     ▼                                  ▼
               return error                Apply each change ──► Verify all at target
                                                  │ any exception or mismatch
                                                  ▼
                                   Restore ALL originals in reverse ──► journal RolledBack
                                                                        (or RestoreFailed)
              success ──► journal Applied ──► history row
```

- **Write-ahead:** originals are on disk before the first write. If the process dies mid-apply, the journal
  stays `InProgress` and `RecoverInterrupted()` restores it at the next start.
- **Self-contained snapshots:** a snapshot stores hive, path, name, kind and encoded value (DWORD, QWORD, SZ,
  EXPAND_SZ, MULTI_SZ, BINARY) plus whether the key existed. Restore needs no catalog, so a backup stays usable
  even if a later version drops that optimization. Unknown value kinds abort the apply during capture.
- **Verified restore:** after restoring, the value is read back and compared, or the key/value is confirmed gone.
- **Integrity:** journals are JSON envelopes with a SHA-256 of the payload; tampered or torn files are reported, never trusted.
- **Honest state:** `WindowsDefaultWhenAbsent` makes an absent value count as "at target" only when Windows' documented default matches, so the app never writes no-op values and takes credit for them.

## Measurement pipeline (0.2)

```
GameProcessWatcher (Games)            poll every 3 s: list PIDs, resolve paths of new PIDs only
        │ GameStarted                 match path against library install folders
        ▼
GamingSessionRecorder (Engine) ──► SessionRepository.Create (conditions + active optimizations)
        │                     └──► PresentMonCapture (Monitoring) if CheckPresentMon() allows:
        │                              signed by Intel + ETW rights; frames filtered by game PIDs
        │ every 1 s: SystemMonitor sample + interval frame time ──► batched AddSamples (5 per write)
        │ GameExited / app exit
        ▼
FrameStatistics.Compute ──► SessionSummary ──► SessionRepository.Complete
        ▼
SessionComparer / OptimizationEffectAnalyzer (Benchmark) ──► UI: Sessions & FPS, "Measured on this PC"
```

Frame statistics definitions (Monitoring/FrameStatistics.cs):
- Average FPS = frames ÷ total time (time-weighted, not the mean of per-frame FPS).
- 1 % low = 1000 ÷ 99th-percentile frame time (≥ 100 frames); 0.1 % low = 1000 ÷ 99.9th percentile (≥ 1000 frames).
- Percentiles use linear interpolation between ranks. Stutter = frame > 2 × median and ≥ 8 ms above it.
- Comparison deltas under 3 % are reported as normal run-to-run variation, never as gains.

A session that was recording when the app crashed is marked `Interrupted` at the next start.

## Data locations

| What | Where |
|---|---|
| Database | `%LOCALAPPDATA%\Aquitera\GameBooster\aquitera.db` |
| Backups (journals) | `%LOCALAPPDATA%\Aquitera\GameBooster\backups\*.journal.json` |
| Logs (1 MB × 5, rotating) | `%LOCALAPPDATA%\Aquitera\GameBooster\logs\` |
| External tools (PresentMon) | `%LOCALAPPDATA%\Aquitera\GameBooster\tools\` |

## Resource use

- Monitoring runs only while the Dashboard is visible (1 s timer). Other pages sample nothing.
- Each counter category is read with one `ReadCategory()` call instead of one `PerformanceCounter` per instance.
- WMI hardware detection and game scans run once in the background and are cached.
- Idle with automatic recording on: one `EnumProcesses` call every 3 s; executable paths are looked up only for PIDs not seen before.
- During a session: one system sample per second, database writes batched every 5 samples, frame times kept as 4-byte floats (≈ 3.5 MB per hour at 240 FPS).

## Where planned modules plug in

| Planned module | Plugs into |
|---|---|
| Profiles, CPU, GPU, Network, Storage optimizers | New `ISettingChange` types + catalog entries in Optimizer |
| PresentMon / FPS, Benchmark | New Monitoring source; results to `MonitoringSamples` / `Benchmarks` tables |
| Bottleneck analyzer, assistant | New rules in Diagnostics consuming monitoring samples |
| Process / Startup managers | New module on Core; protected-process list in Security |
| Updater / profile updates | Signed JSON packages verified before load |
