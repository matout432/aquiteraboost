using Aquitera.GameBooster.Core.Localization;
using Aquitera.GameBooster.Core.Optimization;
using Microsoft.Win32;

namespace Aquitera.GameBooster.Optimizer;

/// <summary>
/// The built-in optimizations. Admission rule: each entry must map to a setting that Windows itself
/// exposes (Settings app / Control Panel) or that Microsoft documents, must be fully reversible,
/// and must not touch security, anti-cheat, BIOS, voltages or clocks.
/// </summary>
public static class OptimizationCatalog
{
    public static readonly Guid HighPerformanceScheme = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    public static IReadOnlyList<OptimizationDefinition> CreateDefault() =>
    [
        new()
        {
            Id = "gaming.game-mode",
            Title = L.T("Enable Windows Game Mode"),
            Description = L.T("Turns on Game Mode (Settings > Gaming > Game Mode)."),
            Explanation = L.T("While a game runs, Game Mode deprioritises Windows Update installs and driver installs and asks Windows to favour the game's threads. It is on by default in Windows 11; this only restores it if it was turned off."),
            Category = OptimizationCategory.Gaming,
            Risk = RiskLevel.Safe,
            EstimatedImpact = L.T("Small. Mainly fewer interruptions from background Windows activity. Not measured on this PC."),
            Modes = [OptimizationMode.Safe, OptimizationMode.Balanced, OptimizationMode.Advanced],
            // Game Mode is on by default since Windows 10 1903: an absent value means "on".
            Changes = [new RegistryValueChange(RegHive.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", RegistryValueKind.DWord, 1) { WindowsDefaultWhenAbsent = 1 }],
        },
        new()
        {
            Id = "background.capture-history-off",
            Title = L.T("Turn off background game recording"),
            Description = L.T("Turns off \"Record what happened\" (Settings > Gaming > Captures)."),
            Explanation = L.T("Background recording keeps a rolling video buffer of your game, which uses the GPU video encoder, some CPU and disk writes all the time. Manual captures (Win+Alt+R) keep working."),
            Category = OptimizationCategory.Background,
            Risk = RiskLevel.Safe,
            EstimatedImpact = L.T("Small to moderate, only if background recording was on. No effect otherwise. Not measured on this PC."),
            Modes = [OptimizationMode.Safe, OptimizationMode.Balanced, OptimizationMode.Advanced],
            // Background recording is off by default: an absent value means "off".
            Changes = [new RegistryValueChange(RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled", RegistryValueKind.DWord, 0) { WindowsDefaultWhenAbsent = 0 }],
        },
        new()
        {
            Id = "power.high-performance-plan",
            Title = L.T("Use the High performance power plan"),
            Description = L.T("Makes \"High performance\" the active power plan (Control Panel > Power Options)."),
            Explanation = L.T("Keeps the processor's minimum state higher and reduces how aggressively it parks cores and lowers clocks, which can reduce frame-time spikes caused by clock ramp-up. Costs more power and heat; not recommended on battery. Some vendor plans (e.g. AMD Ryzen Balanced) are already tuned, so the gain varies."),
            Category = OptimizationCategory.Power,
            Risk = RiskLevel.Low,
            EstimatedImpact = L.T("Varies by CPU: none to small. Higher idle power draw. Not measured on this PC."),
            Compatibility = L.T("Desktop PCs and laptops on AC power. Unavailable on systems where the plan is not installed."),
            Modes = [OptimizationMode.Balanced, OptimizationMode.Advanced],
            Changes = [new PowerPlanChange(HighPerformanceScheme)],
        },
        new()
        {
            Id = "graphics.hardware-gpu-scheduling",
            Title = L.T("Enable hardware-accelerated GPU scheduling"),
            Description = L.T("Turns on HAGS (Settings > System > Display > Graphics > Default graphics settings)."),
            Explanation = L.T("Lets the GPU manage its own video memory scheduling. Required by NVIDIA DLSS Frame Generation. Needs a WDDM 2.7+ GPU and driver; Windows ignores the setting otherwise. Results vary by game and driver: measure before and after."),
            Category = OptimizationCategory.Graphics,
            Risk = RiskLevel.Medium,
            EstimatedImpact = L.T("Varies: neutral on many systems, can slightly lower latency, can be negative with some drivers. Not measured on this PC."),
            Compatibility = L.T("NVIDIA GTX 10-series and newer, AMD RX 5000 and newer, recent Intel Arc, with current drivers."),
            RequiresAdmin = true,
            RequiresRestart = true,
            Modes = [OptimizationMode.Advanced],
            Changes = [new RegistryValueChange(RegHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", RegistryValueKind.DWord, 2)],
        },

        // ---------------- Audio ----------------
        new()
        {
            Id = "audio.communications-ducking-off",
            Title = L.T("Keep game sound at full volume during voice chat"),
            Description = L.T("Sets \"When Windows detects communications activity\" to \"Do nothing\" (Control Panel > Sound > Communications)."),
            Explanation = L.T("By default Windows lowers every other sound by 80% when an app opens a communications stream (Discord, Teams, in-game voice using the communications device). In a game that means footsteps and cues suddenly get quieter as soon as someone talks. Setting it to Do nothing keeps the game mix unchanged. Voice apps that are already running may need a restart to pick it up."),
            Category = OptimizationCategory.Audio,
            Risk = RiskLevel.Safe,
            EstimatedImpact = L.T("No FPS effect. Game audio stays at the same level during voice chat. Not measured on this PC."),
            Compatibility = L.T("Windows 10 / Windows 11."),
            Modes = [OptimizationMode.Safe, OptimizationMode.Balanced, OptimizationMode.Advanced],
            // Absent value = Windows default "Reduce the volume of other sounds by 80%" (1). 3 = "Do nothing".
            Changes = [new RegistryValueChange(RegHive.CurrentUser, @"Software\Microsoft\Multimedia\Audio", "UserDuckingPreference", RegistryValueKind.DWord, 3) { WindowsDefaultWhenAbsent = 1 }],
        },

        // ---------------- Input ----------------
        new()
        {
            Id = "input.mouse-acceleration-off",
            Title = L.T("Turn off mouse acceleration"),
            Description = L.T("Unticks \"Enhance pointer precision\" (Settings > Bluetooth & devices > Mouse > Additional mouse settings > Pointer Options)."),
            Explanation = L.T("With acceleration on, the cursor travels further when you move the mouse faster, so the same hand movement does not always give the same result. Off, cursor distance depends only on distance moved, which helps muscle memory. Games that read raw input (CS2, Valorant, Apex, Fortnite, Overwatch 2…) already ignore this setting; it matters for games and menus that use the Windows cursor. Applies immediately, no sign-out."),
            Category = OptimizationCategory.Input,
            Risk = RiskLevel.Low,
            EstimatedImpact = L.T("No FPS effect. More consistent aim in games that use the Windows cursor; none in raw-input games. The desktop cursor will feel slower at fast movements. Not measured on this PC."),
            Compatibility = L.T("Windows 10 / Windows 11, any mouse."),
            Modes = [OptimizationMode.Balanced, OptimizationMode.Advanced],
            Changes = [new MouseAccelerationChange()],
        },
        new()
        {
            Id = "input.accessibility-shortcuts-off",
            Title = L.T("Turn off accessibility keyboard shortcuts"),
            Description = L.T("Turns off the shortcuts that open Sticky Keys (Shift ×5), Filter Keys (hold right Shift 8 s) and Toggle Keys (hold Num Lock 5 s) (Settings > Accessibility > Keyboard)."),
            Explanation = L.T("Pressing Shift repeatedly or holding it, both common in games, can trigger these shortcuts, which open a dialog and pull you out of a full-screen game. Only the shortcuts are turned off: if you use Sticky, Filter or Toggle Keys, they stay exactly as you set them."),
            Category = OptimizationCategory.Input,
            Risk = RiskLevel.Safe,
            EstimatedImpact = L.T("No FPS effect. Prevents accidental pop-ups that minimise the game. Not measured on this PC."),
            Compatibility = L.T("Windows 10 / Windows 11."),
            Modes = [OptimizationMode.Safe, OptimizationMode.Balanced, OptimizationMode.Advanced],
            Changes =
            [
                new AccessibilityHotkeyChange(AccessibilityFeature.StickyKeys),
                new AccessibilityHotkeyChange(AccessibilityFeature.FilterKeys),
                new AccessibilityHotkeyChange(AccessibilityFeature.ToggleKeys),
            ],
        },

        // ---------------- Network ----------------
        new()
        {
            Id = "network.tcp-windows-defaults",
            Title = L.T("Restore Windows TCP defaults"),
            Description = L.T("Makes sure TCP receive window auto-tuning is \"normal\" and Receive Side Scaling is enabled, as Windows ships them (netsh int tcp set global)."),
            Explanation = L.T("Many \"internet optimizer\" tools and old scripts disable auto-tuning or RSS. Auto-tuning off caps download speed (game downloads and updates, streaming); RSS off forces all network processing onto one CPU core. Microsoft recommends leaving both on. If they are already at their defaults, nothing is changed. Aquitera does not change MTU, congestion control, Nagle or other TCP parameters: it does not lower ping, and online games mostly use UDP."),
            Category = OptimizationCategory.Network,
            Risk = RiskLevel.Low,
            EstimatedImpact = L.T("None if the defaults are in place. Faster downloads and less network CPU load on one core if a tweak had disabled them. No effect on ping. Not measured on this PC."),
            Compatibility = L.T("Windows 10 / Windows 11. Unavailable if the TCP templates were customised individually."),
            RequiresAdmin = true,
            Modes = [OptimizationMode.Balanced, OptimizationMode.Advanced],
            Changes = [TcpGlobalChange.AutoTuningNormal(), TcpGlobalChange.ReceiveSideScalingEnabled()],
        },
    ];
}
