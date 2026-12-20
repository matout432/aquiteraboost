# Changelog

## 0.3.2 — 2026-12-20

### Added
- **French interface.** Every page, message, dialog, optimization description, diagnostic and game-audio explanation is translated (about 600 texts).
  - The language follows Windows by default; choose **Same as Windows / English / Français** on the new Settings page. A change applies after **Restart now** (same rights, no new UAC prompt when already elevated).
  - In-game setting names on the Game Audio page stay as in the games' English menus; their explanations are translated.
  - Logs stay in English. Numbers and dates follow the Windows format.
- **Settings page** (spec page 22): language, Start as administrator, update check at startup, data folder. These options left the sidebar.
- Localization layer `Core/Localization` (`L.T` / `L.F`, English text as key, embedded `fr.json`) and `{l:Tr}` for XAML.
- 8 new tests (158 total). They read the source code: a new text without a French translation, a translation with different `{0}` placeholders or a hard-coded XAML text fails the test run.

### Changed
- Session comparison texts now use the Windows number format (11,1 % on a French system).

## 0.3.1 — 2026-12-20

### Changed
- **Aquitera now starts as administrator.** When opened normally, it asks for administrator rights through the Windows UAC prompt and reopens elevated, so every optimization (TCP, HAGS, power plan…) is available.
  - If you choose No, it runs as a standard user and offers **Restart as administrator** in the sidebar.
  - Turn off **Start as administrator** in the sidebar to stop the prompt.
  - UAC is never bypassed.
  - A warning appears when the elevated copy runs under a different account (standard user + administrator's password), since settings would apply to that account.
- 10 new tests (150 total).

## 0.3.0 — 2026-12-20

Game audio for competitive games.

### Added
- **Game Audio page.** Reads the audio setup through documented Windows APIs, read-only: default and voice-chat output, device type, shared format, spatial renderer, mono audio, ducking. Shows findings and lets you apply or restore voice-chat ducking from the page.
- **Competitive-audio rules:** Bluetooth hands-free / narrowband output (≤ 16 kHz), two spatial processors at once (Windows Sonic / Dolby Atmos plus a game's own HRTF), headset reported as surround, mono audio on, voice chat lowering game sound, HRTF options used with speakers.
- **Sourced game audio profiles** for Call of Duty (Warzone / Black Ops 7 / Modern Warfare 4), Fortnite, Apex Legends, VALORANT, Counter-Strike 2, Rainbow Six Siege X and Overwatch 2.
  - Each setting is labelled "publisher" or "community" and has its reason and sources.
  - The file is validated on load: an unsourced or non-https entry is refused.
  - Games are matched by Steam/Epic id or by their running executable. Aquitera never edits game files.
- New module `Aquitera.GameBooster.Audio`. 25 new tests (113 total).
- **Update check.** At startup, Aquitera asks GitHub for the latest release of `matout432/aquiteraboost`. You can turn this off with "Check at startup" in the sidebar, or run it any time with "Check for updates". When a newer version exists, a banner offers "Download and install".
  - The installer is kept only if its size, its SHA-256 (as published by GitHub) and its MSI identity (product name, upgrade code, version) all match. Otherwise it is deleted.
  - After you confirm, the MSI opens with its usual dialogs and Aquitera closes. Settings, sessions and backups are kept.
  - New module `Aquitera.GameBooster.Updater`. 27 new tests (140 total).

### Fixed
- Spatial sound was reported as on when Windows only offered its stereo fallback (stream available, 0 dynamic objects).

## 0.2.0 release build additions (GitHub release v0.2.0)

### Added
- Audio: keep game sound at full volume during voice chat (communications ducking → "Do nothing").
- Input: turn off mouse acceleration; turn off the Sticky / Filter / Toggle Keys keyboard shortcuts (only the shortcut bit, features untouched). Applied live through SystemParametersInfo.
- Network: restore Windows TCP defaults (receive window auto-tuning normal, RSS enabled) with netsh, verified through CIM; left alone if TCP templates were customised. Admin only.
- New categories Audio, Input, Network. Audio and input items say they are not measurable with FPS.
- SECURITY.md: list of audited and rejected tweaks (Nagle, NetworkThrottlingIndex, MMCSS, queue sizes, HPET…).
- UI snapshot also renders each page's full scrollable content.
- 11 new tests (88 total).
- **MSI installer** (WiX 5.0.2): self-contained x64, per-machine, Start menu shortcut, major upgrades, downgrade protection, Windows 10 1809+ check, optional launch at the end, branded dialogs. `build-installer.ps1` builds it into `dist\`. Install, upgrade, refused downgrade, uninstall and reinstall verified on the test machine with `installer\tests\run-msi-test.ps1`.
- `build-installer.ps1` now relinks the MSI on every run (`--no-incremental`): WiX's up-to-date check ignored a changed version number.
- Application icon (exe, window, Start menu, Add/Remove Programs).
- Only English and French framework resources are shipped (285 → 273 files after removing symbols).

## 0.2.0 — 2026-12-20

Real performance measurement.

### Added
- Frame statistics: average FPS, 1 % / 0.1 % lows, frame-time percentiles, stutters, frame-time variation.
- PresentMon integration (ETW, no injection): CSV parser for 1.x and 2.x columns, capture runner with a named ETW session that is always stopped cleanly. Launched only if signed by Intel Corporation.
- Security module: Authenticode verification, ETW privilege check.
- Game launch/exit detection with read-only process queries.
- Automatic gaming sessions (Engine module): conditions, active optimizations, 1 s samples, frame capture, summary.
- Database migration v2; session repository; crash-interrupted sessions marked at startup.
- Session comparison with noise threshold and comparability warnings; measured effect of each optimization next to its estimate.
- Sessions & FPS page; VRAM in use on the dashboard.
- 30 new tests (76 total).

### Validated on the test machine
- PresentMon 2.6.1 (official Intel release, signature verified) installed; 5-second live capture with Aquitera's arguments works without elevation; real output added as a test fixture (77 tests).
- Capture now passes `--no_console_stats`; PresentMon version read from the file name when the executable has no version resource.

### Fixed
- Comparison text no longer prints French decimal commas inside English sentences.

## 0.1.0 — 2026-12-20

First usable foundation.

### Added
- Transactional optimization engine: write-ahead journal, verification after write, automatic rollback, crash recovery at startup, SHA-256 integrity check.
- Registry and power-plan changes with lossless backup of all common value kinds and verified restore.
- Audited catalog: Game Mode, background game recording off, High performance power plan, hardware-accelerated GPU scheduling (admin).
- Optimization modes Safe / Balanced / Advanced, plus individual selection.
- Hardware detection: CPU, GPU (exact VRAM), memory modules with rated speed from part number, motherboard/BIOS, disks with SSD/HDD and drive letters, OS.
- Live monitoring: CPU total and per thread, GPU utilisation, RAM, commit charge.
- Steam and Epic Games library scanning with SSD/HDD placement per game.
- Diagnostics rules: memory below rated speed (XMP/EXPO off), single memory module, low system-drive space, nearly full game drive, games on HDD.
- SQLite database with versioned migrations and the 12 tables from the specification.
- WPF dark UI: Dashboard, My Hardware, Windows Optimization, Game Library, Optimization History.
- `--ui-snapshot <folder>` UI smoke test.
- 46 automated tests.
