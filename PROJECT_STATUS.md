# PROJECT STATUS — Aquitera Game Booster Ultimate

**Version:** 0.2.0 (real performance measurement) · **Date:** 2026-12-20
**Build:** 0 warnings, 0 errors (.NET SDK 10.0.405) · **Tests:** 88 / 88 passing

This file follows the rule from the specification: nothing is marked done without a test.
"Done" means implemented, compiled, tested on a real machine and wired into the app.

## Test machine

| | |
|---|---|
| OS | Windows 11 Pro, build 26100 (French locale) |
| CPU | AMD Ryzen 7 5800X (8C/16T) |
| GPU | AMD Radeon RX 9070 XT, 16 GB |
| RAM | 2 × 16 GB G.Skill F4-3600C16 |
| Storage | Samsung 990 PRO 2 TB, WD_BLACK SN850X 2 TB (NVMe) |
| Context | Not elevated, member of "Performance Log Users"; desktop PC; PresentMon 2.6.1 installed (Intel-signed, SHA-256 809C3396…845A) |

Not tested yet: Windows 10, NVIDIA, Intel GPU, laptops, elevated (administrator) runs.

## Modules

### Done (tested)

| Module | What works | Tests |
|---|---|---|
| **Core** | Optimization model, setting snapshots, history contract, rotating file logger; session models (frame stats, system stats, conditions) | via all suites |
| **Optimizer** | Registry value changes (HKCU/HKLM, 64-bit view), power-plan changes, **mouse and accessibility changes via SystemParametersInfo** (live, no sign-out), **TCP global defaults via netsh with CIM read-back**, verified restore for every type, 8-entry audited catalog | 7 registry + 3 catalog + 11 sound/input/TCP |
| **Backup** | Transactional executor: capture → write-ahead journal → apply → verify → rollback; crash recovery; SHA-256 integrity; admin gate | 8 |
| **Database** | SQLite, versioned transactional migrations (**v2** adds session columns, tested upgrading a v1 database with data); history, settings and **session** repositories; sessions left open by a crash are marked Interrupted at startup | 3 + 3 |
| **Hardware** | CPU, GPU (exact VRAM), RAM modules with rated speed from part numbers, motherboard/BIOS, disks, OS | 4 + 11 |
| **Monitoring** | CPU total / per thread, GPU utilisation, RAM, commit, **dedicated VRAM in use**. **Frame statistics**: average FPS (time-weighted), 1 % and 0.1 % lows (percentile method, plus slowest-1 % average), median / P95 / P99 / P99.9 frame time, stutters, frame-time variation; minimum frame counts enforced. **PresentMon** CSV parser (1.x and 2.x column names), thread-safe frame collector filtered by game PIDs, capture runner with named ETW session and clean stop | 5 stats + 6 PresentMon |
| **Security** (new) | Authenticode verification with WinVerifyTrust (offline), signer CN and organization; tampered binaries rejected; ETW privilege check (admin or Performance Log Users) | 4 |
| **Games** | Steam and Epic scanners. **Game launch/exit detection**: read-only process query (`PROCESS_QUERY_LIMITED_INFORMATION`), paths resolved once per new PID, multi-process games, launcher handover | 5 + 2 |
| **Engine** (new) | **Automatic gaming sessions**: game start → session opened with conditions (GPU, driver, display mode, power plan, OS build) and active optimizations → 1 s samples (batched writes) + PresentMon capture if allowed → game exit → statistics → stored. One game at a time; session saved on app exit | 1 full lifecycle test with a real process |
| **Benchmark** (new) | **Session comparison**: per-metric delta with 3 % noise threshold, chronological order, warnings for different game, driver, display mode, power plan, Windows build, short captures, too few frames, very different lengths, and always "same scene?". **Measured effect per optimization** (Smart Performance Engine step 9), flagged when other settings changed too | 5 |
| **Diagnostics** | Findings with facts / recommendation / confidence / how to verify. RAM speed, single module, drive space, games on HDD | 6 |
| **UI (WPF, MVVM)** | Dashboard (+ VRAM), My Hardware, Windows Optimization (+ **"Measured on this PC"** line under each estimate), Game Library, **Sessions & FPS** (recorder status with live FPS, PresentMon status and tools folder, session list and details with FPS chart, two-session comparison, delete with confirmation), History | UI snapshot: 6 pages render, 0 binding errors |
| **Installer** (new) | WiX 5.0.2 MSI, self-contained .NET 10 (49.6 MB), per-machine into Program Files, Start menu shortcut with icon, major upgrade + downgrade protection, Windows 10 1809+ launch condition, user data preserved across upgrade/uninstall | ICE validation with 0 warnings (ICE60 suppressed, documented); table inspection (version, upgrade code, conditions, shortcut, 273 files = publish minus symbols); administrative extraction; extracted app run with system .NET hidden: runtime loaded from the install folder, 6 pages, 0 binding errors. **Real install cycle** (`installer\tests\run-msi-test.ps1`, elevated): install 0.2.0 → upgrade to 0.2.1 → downgrade to 0.2.0 refused (1603, correct message) → uninstall (folder, shortcut and ARP entry removed) → reinstall; 273 files, Start menu shortcut, ARP version and icon checked at each step; user data unchanged throughout; installed app launched non-elevated: 6 pages, 0 binding errors |

### In progress / minimal

| Area | State |
|---|---|
| **PresentMon live capture** | Validated: PresentMon 2.6.1 ran with Aquitera's exact arguments **without elevation** (account in Performance Log Users), 302 frames in 5 s, real output stored as a regression fixture and parsed with 0 rejected rows. The app detects it as ready. **Not yet done:** a full automatic session recorded while a real game is played. |
| Smart Performance Engine | Steps 1, 3, 5-8, 9 (measured result from sessions) and 10 exist. **Missing:** step 2 (performance analysis) and step 4 (bottleneck identification). |
| Game detection | Polls the process list every 3 s (one system call, path lookups only for new PIDs). ETW process-start events would avoid polling but need administrator rights. |
| Optimization catalog | 8 audited entries: Game Mode, background recording, power plan, HAGS, **voice-chat ducking off (Audio), mouse acceleration off and accessibility shortcuts off (Input), TCP Windows defaults (Network)**. Tweaks audited and rejected are listed in SECURITY.md. |
| Theme system | Dark theme only. |

### Not started (planned in ROADMAP.md)

Temperatures / power / live clocks (sensor driver) · overlay · Benchmark Center (synthetic tests) · Bottleneck Analyzer ·
Game Profiles and the per-game profile database · temporary per-session optimizations · Process Manager · Startup Manager ·
Driver Center · Network analysis · Storage SMART / latency · CPU priority / affinity · other launchers' scanners ·
local assistant · PDF/CSV export · global search, notifications, beginner/expert modes · code signing, updater · C++ components.

## Known bugs and limitations

- **FPS needs PresentMon** (Intel, MIT licence) placed by the user in `%LOCALAPPDATA%\Aquitera\GameBooster\tools`, and administrator rights or "Performance Log Users" membership. Aquitera does not download it. Only an executable with a valid signature from **Intel Corporation** is launched.
- PresentMon 2.6.1 output verified (header `msBetweenPresents`, its own column order; parsing is by name, case-insensitive). PresentMon 2.6.1 has no version resource: the version is read from the release file name.
- Without elevation, PresentMon cannot name processes started by another account or very short-lived ones (shown as `<unknown>`). Games started by the user are not affected.
- GPU load in sessions is the busiest engine of all processes, RAM and VRAM are whole-system values, not per game.
- The comparison cannot know whether the same part of the game was played: it always says so.
- Only one game is recorded at a time; a second game started meanwhile is logged and ignored.
- Temperatures, power and live clocks are not read (need a kernel-mode sensor driver). Deferred from 0.2: shipping a third-party kernel driver needs its own security review.
- Display mode comes from `Win32_VideoController` (primary mode only on multi-monitor setups).
- HKLM optimizations require running the app as administrator.
- MSI tested for real on the test machine only (Windows 11 24H2), silently (`/qn`): the interactive dialogs and the finish-page "Launch" checkbox were not clicked through, and Windows 10 is untested. The MSI and exe are **not code-signed** (SmartScreen warning) and there is **no licence (EULA) page** yet.
- Uninstall does not restore applied optimizations; backups are kept so a reinstall can restore them.
- Build output goes to `%TEMP%\aquitera-build` when the checkout path is deep (MAX_PATH workaround, see README).
- **No real-settings apply/restore was executed in this session.** Registry changes are tested against a throwaway HKCU key; mouse, accessibility and TCP changes against in-memory fakes of the Windows APIs, plus read-only checks of the real APIs. The real netsh write path needs administrator rights and has not been executed.
- Mouse acceleration, accessibility shortcuts and TCP defaults were already at target on the test machine, so they show "Already set this way before Aquitera".

## Tests run

| Suite | Count | Result | Notes |
|---|---|---|---|
| Registry changes | 7 | ✅ | Real registry, isolated key, removed after each test |
| Sound / input / TCP | 8 + 3 read-only | ✅ | Apply, exact restore, rollback on later failure, shortcut bit only, unchanged-when-already-off, netsh without effect detected, customised TCP templates left alone; real API reads match the user profile |
| Transactional executor | 8 | ✅ | Rollback, verification failure, crash recovery, admin gate, tamper detection |
| Database | 3 + 3 | ✅ | Includes v1 → v2 upgrade with existing data, cascade delete, crash-interrupted sessions |
| Hardware & monitoring | 4 | ✅ | Real WMI and counters, French locale |
| Catalog | 3 | ✅ | Every estimate must say "Not measured" |
| Game scanners | 5 | ✅ | |
| Diagnostics | 16 | ✅ | |
| Frame statistics | 5 | ✅ | Hand-computed expected values, minimum frame counts, invalid input |
| PresentMon parsing | 7 + 5 name cases | ✅ | 1.x and 2.x headers, **real PresentMon 2.6.1 capture**, malformed rows, PID filtering, interval averages |
| Security | 4 | ✅ | Microsoft-signed binary trusted; unsigned, missing and **one-byte-tampered** binaries rejected |
| Game process watcher | 2 | ✅ | Real process copied into a fake install folder: start, no duplicate start, exit |
| Session recorder | 1 | ✅ | Full lifecycle with a real process, without PresentMon: no FPS invented, samples stored |
| Session comparison | 5 | ✅ | Better / noise / warnings / missing frame data / optimization attribution |
| UI snapshot | 6 pages | ✅ | `AquiteraGameBooster.exe --ui-snapshot <dir>`: 0 WPF binding errors |

Missing test types: full session recorded during real gameplay, elevated run of the TCP change, Windows 10 / NVIDIA / Intel / laptop, idle performance budget, automated UI interaction.
