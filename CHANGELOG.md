# Changelog

## Unreleased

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
