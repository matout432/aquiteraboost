# Aquitera Game Booster Ultimate

A Windows gaming performance suite that only does what it can measure and only changes what it can undo.

> **Status: 0.3.0, game audio.** See [PROJECT_STATUS.md](PROJECT_STATUS.md) for exactly what works,
> what is tested, and what is not built yet. Benchmarks, overlay and most of the 22 planned pages are on the [ROADMAP](ROADMAP.md).

## What it does today

- **Dashboard:** live CPU (total and per thread), GPU and memory load from Windows performance counters, plus *findings*: problems detected on your PC, each with the measured facts, a recommendation, a confidence level and how to check it yourself.
- **My Hardware:** CPU, GPU with exact VRAM and driver, memory modules (running speed vs rated speed), motherboard and BIOS, disks (NVMe/SATA, SSD/HDD), Windows version.
- **Windows Optimization:** a small, audited set of reversible settings. Each one shows its current value, target value, risk, and an *estimated* impact that is never presented as measured. Apply individually or by mode (Safe / Balanced / Advanced).
- **Game Audio:** sound setup for competitive games.
  - It reads what Windows reports for your output: headset or speakers, sample rate, spatial sound, mono audio, voice-chat ducking.
  - It flags real problems, such as a Bluetooth headset stuck in hands-free quality or two spatial processors at once.
  - It shows sourced in-game settings for Call of Duty (Warzone / BO7 / MW4), Fortnite, Apex, VALORANT, CS2, Rainbow Six Siege X and Overwatch 2. Each is labelled as documented by the publisher or as community consensus.
  - Aquitera does not edit game files.
- **Game Library:** Steam and Epic Games installs, flagging games that sit on a hard disk.
- **Sessions & FPS:** each time a library game runs, a session is recorded automatically: CPU, GPU, RAM and VRAM load every second, and with PresentMon installed, every frame (average FPS, 1 % / 0.1 % lows, frame-time percentiles, stutters). Two sessions can be compared, with warnings when conditions differ. The Optimization page shows the *measured* effect next to each estimate.
- **Optimization History:** every apply, restore, rollback and recovery, with the backups available.
- **Languages:** English and French. By default the language of Windows; change it on the **Settings** page.
- **Updates:** at startup Aquitera checks this repository's latest GitHub release. You can turn this off on the Settings page.
  - When a newer version exists, a banner offers to download it.
  - The installer is verified: size, GitHub's SHA-256, and the MSI's product identity and version.
  - After you confirm, it opens with its normal dialogs; settings and backups are kept.

### Enabling FPS measurement

1. Download the **PresentMon console application** from Intel's official GitHub releases (`github.com/GameTechDev/PresentMon/releases`).
2. Put the `.exe` in `%LOCALAPPDATA%\Aquitera\GameBooster\tools` (the Sessions & FPS page has a button that opens it).
3. Run Aquitera as administrator, or add your account to the Windows group **Performance Log Users** (then sign out and in).

Aquitera checks the file's digital signature and only launches it if it is validly signed by Intel Corporation.

## Safety model

Every optimization runs as a transaction: back up the originals to disk → apply → read back and verify → roll everything back on any failure.
If the app or PC crashes mid-change, the next start restores the originals. Details in [ARCHITECTURE.md](ARCHITECTURE.md) and [SECURITY.md](SECURITY.md).

Aquitera never touches the BIOS, voltages, clocks, antivirus, anti-cheat or the page file.

## Build and run

Requirements: Windows 10 2004+ or Windows 11, x64, [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build
```

```powershell
dotnet test
```

```powershell
dotnet run --project src\Aquitera.GameBooster.UI
```

Aquitera asks for administrator rights when it starts, through the normal Windows UAC prompt, so every optimization is available. If you decline, it runs as a standard user, locks the administrator-only optimizations, and offers a **Restart as administrator** button. Turn off **Start as administrator** on the Settings page to stop the prompt.

**Build output location:** when the repository sits in a short path, output goes to `artifacts\`. In deep folders,
where `obj\` paths would exceed Windows' 260-character limit, it goes to `%TEMP%\aquitera-build\` instead (see `Directory.Build.props`).

UI smoke test (renders every page to PNG, logs WPF binding errors, changes nothing):

```powershell
AquiteraGameBooster.exe --ui-snapshot C:\temp\aquitera-ui
```

## Installer (MSI)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1
```

Produces `dist\AquiteraGameBoosterUltimate-<version>-x64.msi` (about 50 MB):
- **Self-contained:** the .NET 10 runtime is included, nothing to install first.
- Installs for all users into `C:\Program Files\Aquitera\Game Booster Ultimate` (one UAC prompt), Start menu shortcut, uninstall from Settings > Apps.
- Requires Windows 10 1809+ or Windows 11, 64-bit (checked by the installer).
- A newer MSI upgrades the installed version in place; installing an older one over a newer one is refused.
- User data in `%LOCALAPPDATA%\Aquitera\GameBooster` (database, optimization backups, logs, PresentMon) is never touched by install, upgrade or uninstall. **Uninstalling does not undo applied optimizations:** restore them in the app first, or reinstall later to restore them from the kept backups.
- Built with WiX Toolset 5.0.2 (`installer\`). The installer art and app icon are generated by `tools\make-installer-art.ps1` and `tools\make-icon.ps1`.
- Install-cycle test (install, upgrade, refused downgrade, uninstall, reinstall; one UAC prompt): `installer\tests\run-msi-test.ps1`.
- **Not signed yet:** Windows SmartScreen will show "Windows protected your PC" (More info > Run anyway) until the MSI and exe are signed with a code-signing certificate.

## Repository layout

```
installer/                           WiX MSI project (Package.wxs)
build-installer.ps1                  publish + MSI build
src/
  Aquitera.GameBooster.Core          contracts, logging
  Aquitera.GameBooster.Optimizer     registry & power-plan changes, catalog, restorer
  Aquitera.GameBooster.Backup        transactional executor, journal store
  Aquitera.GameBooster.Database      SQLite, migrations, repositories
  Aquitera.GameBooster.Hardware      WMI detection, memory part numbers
  Aquitera.GameBooster.Monitoring    performance counters
  Aquitera.GameBooster.Games         Steam / Epic scanners
  Aquitera.GameBooster.Diagnostics   findings rules
  Aquitera.GameBooster.UI            WPF app
tests/
  Aquitera.GameBooster.Tests         xUnit, runs against the real machine
```
