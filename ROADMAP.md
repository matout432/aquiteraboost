# Roadmap

Ordered by the spec's absolute priority: optimization-engine quality, reliable Windows changes,
real performance measurement, complete restoration.

## 0.2 — Real performance measurement ✅ (0.2.0)
- Done: frame statistics, PresentMon integration, automatic sessions, before/after comparison with warnings, measured effect per optimization (step 9), launch/exit detection.

## 0.2.1 — Validation
- First live PresentMon capture on the test machine (elevated), check the 2.x CSV columns, compare FPS with another tool.
- Temperatures, power, live clocks: evaluate a sensor source (LibreHardwareMonitor needs a kernel driver: security review first), clearly marked unavailable otherwise. Temperature then joins the comparison conditions.
- CSV export of a session's frame times.

## 0.3 — Games and automation
- Scanners: Battle.net, Riot, Ubisoft Connect, EA App, GOG, Xbox / Microsoft Store, manual add.
- Temporary per-session changes restored on game exit (launch/exit detection is done; ETW process events when elevated).
- Game profile database (versioned, signed JSON, updatable without an app update). Only documented settings, each with a source.
- AUTOMATIC / MANUAL / EXPERT levels. Hard-coded protection: antivirus, anti-cheat and essential services are never touched.

## 0.4 — More optimizations (each audited, sourced, reversible)
- Elevated helper service so HKLM changes don't require running the whole UI as admin.
- Process priority / affinity per game (session-scoped), startup-app manager (reversible disable).
- Network: adapter power saving, DNS latency comparison (no ping promises), documented NIC settings only. (TCP defaults restore: done.)
- Audio: per-device options (enhancements, exclusive mode), opt-in, with per-device backup.
- Input: Windows 11 "Do not disturb while gaming" once a documented, reversible way to set it exists.
- Storage: SMART health and temperature, free-space cleanup with preview, HDD→SSD move guidance. Never defragment SSDs.

## 0.5 — Analysis
- Bottleneck analyzer from multi-sample data (never from a single utilisation figure), with confidence and how to verify.
- Benchmark Center (CPU, GPU, RAM, storage, network) with reproducible settings.
- Local assistant answering "why low/unstable FPS" from collected facts, separating facts / hypotheses / recommendations.
- PDF/CSV export.

## 1.0 — Product
- Themes (Dark, Dark Blue, Midnight, Light), beginner/expert modes, notifications, global search.
- WiX MSI installer: **done** (unsigned). Still to do: code signing of exe and MSI, EULA page, install / upgrade / uninstall test on a clean Windows 10 (done on the Windows 11 test machine), offer to restore applied optimizations before uninstall, signed updater keeping user data.
- Compatibility matrix: Windows 10/11 × NVIDIA/AMD/Intel × desktop/laptop.
- Idle budget enforced by test: < 1 % CPU, < 120 MB RAM with the dashboard closed.
