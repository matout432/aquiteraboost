using Aquitera.GameBooster.Backup;
using Aquitera.GameBooster.Core.Optimization;
using Aquitera.GameBooster.Optimizer;
using Microsoft.Win32;

namespace Aquitera.GameBooster.Tests;

/// <summary>In-memory stand-in for SystemParametersInfo: tests never change the real mouse or keyboard settings.</summary>
public sealed class FakeSystemParameters : ISystemParameters
{
    public int[] Mouse = [6, 10, 1]; // Windows default: acceleration on
    public Dictionary<AccessibilityFeature, uint> Flags = new()
    {
        [AccessibilityFeature.StickyKeys] = 510, // Windows defaults, hotkey bit 0x4 set
        [AccessibilityFeature.FilterKeys] = 126,
        [AccessibilityFeature.ToggleKeys] = 62,
    };
    public int SetCalls;

    public int[] GetMouse() => (int[])Mouse.Clone();
    public void SetMouse(int[] values) { SetCalls++; Mouse = (int[])values.Clone(); }
    public uint GetAccessibilityFlags(AccessibilityFeature f) => Flags[f];
    public void SetAccessibilityFlags(AccessibilityFeature f, uint flags) { SetCalls++; Flags[f] = flags; }
}

/// <summary>In-memory stand-in for netsh + CIM.</summary>
public sealed class FakeTcpBackend : ITcpGlobalBackend
{
    public Dictionary<string, int> AutoTuning = new() { ["Internet"] = 0, ["InternetCustom"] = 0, ["Datacenter"] = 0 };
    public int Rss = 0;
    public bool IgnoreSets; // simulates netsh "succeeding" without effect
    public List<string> Commands { get; } = [];

    public IReadOnlyDictionary<string, int> Read(string parameter) =>
        parameter == TcpGlobalChange.AutoTuning ? new Dictionary<string, int>(AutoTuning) : new Dictionary<string, int> { ["Global"] = Rss };

    public void Set(string parameter, string token)
    {
        Commands.Add($"{parameter}={token}");
        if (IgnoreSets) return;
        if (parameter == TcpGlobalChange.AutoTuning)
        {
            var v = Array.IndexOf(new[] { "disabled", "highlyrestricted", "restricted", "normal", "experimental" }, token);
            foreach (var k in AutoTuning.Keys.ToList()) AutoTuning[k] = v;
        }
        else Rss = token == "enabled" ? 1 : 0;
    }
}

public class InputAudioNetworkTests
{
    private static OptimizationDefinition Opt(bool admin, params ISettingChange[] changes) => new()
    {
        Id = "test.opt", Title = "T", Description = "d", Explanation = "e",
        Category = OptimizationCategory.Input, Risk = RiskLevel.Safe, EstimatedImpact = "none",
        RequiresAdmin = admin, Changes = changes,
    };

    private static TransactionalExecutor Executor(TempDir dir, FakeSystemParameters? sp = null, FakeTcpBackend? tcp = null) =>
        new(new JournalStore(dir.Path), new TestRestorer(new SnapshotRestorer(sp, tcp)), new InMemoryHistory(), () => true);

    [Fact]
    public void Mouse_acceleration_apply_and_restore_exact_values()
    {
        using var dir = new TempDir();
        var sp = new FakeSystemParameters();
        var exec = Executor(dir, sp);
        var opt = Opt(false, new MouseAccelerationChange(sp));

        Assert.Equal(OptimizationState.NotApplied, exec.Evaluate(opt, out _));
        Assert.True(exec.Apply(opt).Success);
        Assert.Equal(new[] { 0, 0, 0 }, sp.Mouse);
        Assert.Equal(OptimizationState.Applied, exec.Evaluate(opt, out _));

        Assert.True(exec.Restore(exec.GetRestorableJournal(opt.Id)!.Id).Success);
        Assert.Equal(new[] { 6, 10, 1 }, sp.Mouse);
    }

    [Fact]
    public void Mouse_acceleration_already_off_is_not_rewritten()
    {
        using var dir = new TempDir();
        var sp = new FakeSystemParameters { Mouse = [0, 0, 0] };
        var opt = Opt(false, new MouseAccelerationChange(sp));
        Assert.Equal(OptimizationState.Applied, Executor(dir, sp).Evaluate(opt, out _));
        Assert.Equal(0, sp.SetCalls);
    }

    [Fact]
    public void Accessibility_change_clears_only_the_shortcut_bit_and_restores_exactly()
    {
        using var dir = new TempDir();
        var sp = new FakeSystemParameters();
        sp.Flags[AccessibilityFeature.StickyKeys] = 510 | 0x1; // the user has Sticky Keys itself turned ON
        var exec = Executor(dir, sp);
        var opt = Opt(false,
            new AccessibilityHotkeyChange(AccessibilityFeature.StickyKeys, sp),
            new AccessibilityHotkeyChange(AccessibilityFeature.FilterKeys, sp),
            new AccessibilityHotkeyChange(AccessibilityFeature.ToggleKeys, sp));

        Assert.True(exec.Apply(opt).Success);
        Assert.Equal(507u, sp.Flags[AccessibilityFeature.StickyKeys]);  // 511 without 0x4: feature still on
        Assert.Equal(122u, sp.Flags[AccessibilityFeature.FilterKeys]);  // Windows' own "shortcut off" values
        Assert.Equal(58u, sp.Flags[AccessibilityFeature.ToggleKeys]);

        Assert.True(exec.Restore(exec.GetRestorableJournal(opt.Id)!.Id).Success);
        Assert.Equal(511u, sp.Flags[AccessibilityFeature.StickyKeys]);
        Assert.Equal(126u, sp.Flags[AccessibilityFeature.FilterKeys]);
        Assert.Equal(62u, sp.Flags[AccessibilityFeature.ToggleKeys]);
    }

    [Fact]
    public void Input_change_is_rolled_back_when_a_later_change_fails()
    {
        using var dir = new TempDir();
        var sp = new FakeSystemParameters();
        var result = Executor(dir, sp).Apply(Opt(false, new MouseAccelerationChange(sp), new ThrowingChange()));
        Assert.False(result.Success);
        Assert.Equal(new[] { 6, 10, 1 }, sp.Mouse);
    }

    [Fact]
    public void Tcp_defaults_apply_with_netsh_and_restore_original_values()
    {
        using var dir = new TempDir();
        var tcp = new FakeTcpBackend();
        var exec = Executor(dir, tcp: tcp);
        var opt = Opt(true, TcpGlobalChange.AutoTuningNormal(tcp), TcpGlobalChange.ReceiveSideScalingEnabled(tcp));

        Assert.Equal(OptimizationState.NotApplied, exec.Evaluate(opt, out _));
        var r = exec.Apply(opt);
        Assert.True(r.Success, r.Message);
        Assert.Equal(new[] { "autotuninglevel=normal", "rss=enabled" }, tcp.Commands);
        Assert.All(tcp.AutoTuning.Values, v => Assert.Equal(3, v));

        Assert.True(exec.Restore(exec.GetRestorableJournal(opt.Id)!.Id).Success);
        Assert.All(tcp.AutoTuning.Values, v => Assert.Equal(0, v));
        Assert.Equal(0, tcp.Rss);
        Assert.Contains("autotuninglevel=disabled", tcp.Commands);
    }

    [Fact]
    public void Tcp_change_that_does_not_take_effect_is_reported_and_rolled_back()
    {
        using var dir = new TempDir();
        var tcp = new FakeTcpBackend { IgnoreSets = true };
        var r = Executor(dir, tcp: tcp).Apply(Opt(true, TcpGlobalChange.AutoTuningNormal(tcp)));
        Assert.False(r.Success);
        Assert.All(tcp.AutoTuning.Values, v => Assert.Equal(0, v));
    }

    [Fact]
    public void Customised_tcp_templates_are_left_alone()
    {
        using var dir = new TempDir();
        var tcp = new FakeTcpBackend();
        tcp.AutoTuning["Datacenter"] = 3; // templates disagree
        var exec = Executor(dir, tcp: tcp);
        var opt = Opt(true, TcpGlobalChange.AutoTuningNormal(tcp));
        Assert.Equal(OptimizationState.Unavailable, exec.Evaluate(opt, out var reason));
        Assert.Contains("different values", reason);
        Assert.False(exec.Apply(opt).Success);
        Assert.Empty(tcp.Commands);
    }

    [Fact]
    public void Audio_ducking_absent_value_counts_as_windows_default_and_restores_to_absent()
    {
        using var sb = new RegistrySandbox();
        using var dir = new TempDir();
        var exec = Executor(dir);
        var change = new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "UserDuckingPreference", RegistryValueKind.DWord, 3) { WindowsDefaultWhenAbsent = 1 };
        var opt = Opt(false, change);

        Assert.Equal(OptimizationState.NotApplied, exec.Evaluate(opt, out _)); // absent = reduce by 80 %
        Assert.True(exec.Apply(opt).Success);
        Assert.Equal(3, sb.Get("UserDuckingPreference").Value);
        Assert.True(exec.Restore(exec.GetRestorableJournal(opt.Id)!.Id).Success);
        Assert.Null(sb.Get("UserDuckingPreference").Value);
    }
}

/// <summary>Read-only checks against the real Windows APIs: nothing is written.</summary>
public class InputNetworkSystemReadTests
{
    [Fact]
    public void Real_mouse_and_accessibility_reads_match_the_user_profile()
    {
        var sp = Win32SystemParameters.Instance;
        var mouse = sp.GetMouse();
        using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Mouse")!;
        Assert.Equal(int.Parse((string)key.GetValue("MouseThreshold1")!), mouse[0]);
        Assert.Equal(int.Parse((string)key.GetValue("MouseThreshold2")!), mouse[1]);
        Assert.Equal(int.Parse((string)key.GetValue("MouseSpeed")!), mouse[2]);

        foreach (var (feature, sub) in new[] { (AccessibilityFeature.StickyKeys, "StickyKeys"), (AccessibilityFeature.FilterKeys, "Keyboard Response"), (AccessibilityFeature.ToggleKeys, "ToggleKeys") })
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"Control Panel\Accessibility\{sub}");
            if (k?.GetValue("Flags") is string flags)
                Assert.Equal(uint.Parse(flags), sp.GetAccessibilityFlags(feature));
        }
    }

    [Fact]
    public void Real_tcp_settings_are_readable()
    {
        var auto = NetshTcpBackend.Instance.Read(TcpGlobalChange.AutoTuning);
        Assert.NotEmpty(auto);
        Assert.All(auto.Values, v => Assert.InRange(v, 0, 4));
        var rss = NetshTcpBackend.Instance.Read(TcpGlobalChange.Rss);
        Assert.InRange(Assert.Single(rss).Value, 0, 1);
    }

    [Fact]
    public void New_catalog_entries_evaluate_on_this_pc()
    {
        var exec = new TransactionalExecutor(new JournalStore(Path.GetTempPath()), new SnapshotRestorer(), null, () => false);
        foreach (var id in new[] { "audio.communications-ducking-off", "input.mouse-acceleration-off", "input.accessibility-shortcuts-off", "network.tcp-windows-defaults" })
        {
            var d = OptimizationCatalog.CreateDefault().Single(o => o.Id == id);
            var state = exec.Evaluate(d, out var reason);
            Assert.True(state != OptimizationState.Unavailable, $"{id}: {reason}");
            foreach (var c in d.Changes) Assert.False(string.IsNullOrEmpty(c.CurrentValueDisplay()));
        }
    }
}
