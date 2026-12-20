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

Added in 0.3:
- **Audio** → Core, Diagnostics (Finding model), Games (library ids).
  - `WindowsAudioInspector` reads, read-only, through MMDevice, IAudioClient::GetMixFormat, ISpatialAudioClient and two HKCU values.
  - `CompetitiveAudioAdvisor` holds pure rules over an `AudioSnapshot`, tested with synthetic snapshots.
  - `GameAudioCatalog` is the embedded `Profiles/game-audio-profiles.json`. It is schema-checked on load: a source is required for each game and https only. Update the JSON, not the code, when a game changes its menus.
  - The only change the Game Audio page makes is the existing `audio.communications-ducking-off` optimization, through the transactional executor.
- **Updater** → Core only.
  - `GitHubUpdateChecker` makes one anonymous request to `api.github.com/repos/matout432/aquiteraboost/releases/latest`. It parses the answer and compares the tag (`vX.Y.Z`) with the assembly version.
  - `UpdateDownloader` streams the asset to `updates\<name>.partial` while hashing it. It checks the size and GitHub's `sha256:` digest, then `MsiPackageInspector` reads the MSI's Property table read-only. Only then is the file renamed.
  - `UpdateInstaller` starts `msiexec /i` with its normal UI and a verbose log in `logs\update-<version>.log`.
  - The UI (`UpdateViewModel`) runs the check 3 s after startup, shows the banner, and closes the app once the installer has started.
  - Releasing: the asset must be named `AquiteraGameBoosterUltimate-<version>-x64.msi` (what `build-installer.ps1` produces), and the tag `v<version>` must match the MSI's ProductVersion.

Rules:
- **Localization:** user-facing text goes through `Core.Localization.L` (`L.T("English text")`, `L.F("format {0}", …)`) in C# and `{l:Tr 'English text'}` in XAML. The English text is the key; French lives in the embedded `Core/Localization/fr.json`. The language is chosen once at startup (setting `ui.language`: system | en | fr), so a change applies after a restart. Logs and exception texts stay English. `LocalizationTests` fails when a text has no French entry.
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
