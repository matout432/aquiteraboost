# Security

## Principles

1. **Nothing changes without the user's confirmation.** Each apply and restore shows the exact values (current → target) first.
2. **Everything is reversible and traceable.** Originals are journaled before any write, every action is recorded in the history, and the log file is append-only and rotating.
3. **No partial states.** A failure at any step rolls back every change of that optimization; an interrupted run is rolled back at the next start.
4. **Visible elevation, never silent.** The executable is `asInvoker`. With "Start as administrator" on (the default since 0.3.1), it asks Windows for an elevated copy through the normal UAC prompt (`runas`) and closes itself. UAC is never bypassed: there are no scheduled-task or auto-elevating COM tricks. If the prompt is declined, the app keeps running as a standard user with the admin-only optimizations locked. The setting can be turned off on the Settings page. The elevated copy waits for the original process to exit before it opens the database. It also warns when it runs under a different account than the one that started it (a standard user typing an administrator's credentials), because HKCU changes would then apply to that account.
5. **Never touched, ever:** BIOS/UEFI, voltages, CPU/GPU clocks, antivirus and security features, anti-cheat software, the page file (never disabled), Windows Update, and SSD defragmentation.
6. **No internet scripts.** Every catalog entry maps to a setting Windows exposes in Settings or Control Panel, or that Microsoft documents. Each one has an explanation and an estimate labelled "Not measured".
7. **No injection.** Monitoring uses Windows performance counters; FPS capture uses ETW through PresentMon, never DLL injection. Game detection opens processes with `PROCESS_QUERY_LIMITED_INFORMATION` only (the same access as Task Manager) and never reads their memory.
8. **External tools are verified before launch.** PresentMon is started only if `WinVerifyTrust` validates its embedded Authenticode signature and the certificate organization is Intel Corporation. A modified, unsigned or differently signed file is refused and the reason is shown. Aquitera never downloads executables itself.
9. **Named, owned ETW session.** The capture uses the session name `AquiteraGameBooster` and is stopped explicitly when a game exits or the app closes, so no tracing session is left running.

## Updates

- **What is sent:** one anonymous HTTPS GET to GitHub's API per check, with the User-Agent `AquiteraGameBooster/<version>`. No account, identifier, hardware or usage data is sent. It can be turned off ("Check at startup").
- **What is accepted:**
  - The asset named exactly for the release version, on `github.com` over HTTPS.
  - Exactly the published size, with a SHA-256 equal to the digest GitHub computes for the asset.
  - An MSI whose ProductName, UpgradeCode and ProductVersion are Aquitera's and that version.
  - Anything else is deleted. When there is no published digest, Aquitera refuses to install and sends the user to the release page.
- **Nothing installs silently.** The user clicks Download, confirms, and then sees the MSI's dialogs and the Windows UAC prompt.
- **Limit:** without code signing, an attacker who controls the GitHub account could publish a matching release. Code-signing the MSI and checking its Authenticode publisher before launch is planned for 1.0. The PresentMon check already does this for Intel.

## Audited and rejected tweaks

Popular "gaming tweaks" reviewed for the catalog and **not** included, with the reason. They are not applied by Aquitera.

| Tweak | Why it is rejected |
|---|---|
| Disable Nagle (`TcpAckFrequency=1`, `TCPNoDelay=1` per interface) | Affects TCP only; competitive online games use UDP, and games that need low-latency TCP set `TCP_NODELAY` themselves. Increases ACK traffic. No measurable gain. |
| `NetworkThrottlingIndex=0xFFFFFFFF`, `SystemResponsiveness=0` (MMCSS) | Vista-era multimedia throttling; no documented gaming benefit. `SystemResponsiveness=0` can starve background audio and system tasks. |
| MMCSS "Games" task priority / GPU priority edits | Only affects programs that register with MMCSS under "Games", which almost no game does. Undocumented effect. |
| Disable TCP auto-tuning, change congestion provider, change MTU | Harmful or blind (spec rule). Aquitera only restores the Windows defaults. |
| "Ping reducers" / DNS changes presented as lowering latency | DNS only affects name lookups, not game traffic latency (spec rule). |
| `MouseDataQueueSize` / `KeyboardDataQueueSize` reduction | Undocumented; too small a buffer can drop input events. |
| Custom mouse acceleration curves ("MarkC fix") | Replaces Windows curves with third-party values; turning acceleration off achieves the goal with a documented setting. |
| Disable HPET / dynamic tick (`bcdedit`) | Boot configuration change, inconsistent results, can break timers; out of scope for a reversible user-mode tool. |
| Disable audio enhancements, exclusive mode, sample rate | Per-device settings with device-specific effects; needs per-device support (planned, opt-in, see ROADMAP). |
| Turn spatial sound / loudness equalization on or off by writing the endpoint's `FxProperties` / `Properties` registry keys | Undocumented storage that Windows can overwrite or reinterpret. Aquitera detects the state through ISpatialAudioClient and opens Windows' own setting instead. Guides also disagree on loudness equalization. |
| Editing game config files (`GameUserSettings.ini`, CoD/Apex config files) to force audio options | Key names are undocumented and change with updates, and anti-cheat-protected games may treat modified files as tampering. In-game settings are shown as recommendations only. |

## Backups

- Stored in `%LOCALAPPDATA%\Aquitera\GameBooster\backups`, one JSON file per change, with a SHA-256 of the content.
- A file that fails its integrity check is ignored and reported, never used for a restore.
- Writes are flushed to disk and atomically renamed, so a crash leaves either the old or the new file.

## Not yet implemented

- Code signing of binaries and installer.
- Signed update and profile packages.
- An elevated helper service with a narrow, audited command surface (needed before HKLM changes can run without an elevated UI).
- A protected-process list (needed before the Process Manager ships).

## Reporting

Report security issues privately to the maintainers, not in a public issue.
