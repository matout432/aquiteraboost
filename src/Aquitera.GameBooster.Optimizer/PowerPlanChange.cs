using Aquitera.GameBooster.Core.Localization;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Aquitera.GameBooster.Core.Optimization;

namespace Aquitera.GameBooster.Optimizer;

/// <summary>Switches the active Windows power scheme (powrprof API, same as powercfg /setactive).</summary>
public sealed class PowerPlanChange(Guid targetScheme) : ISettingChange
{
    public const string TypeName = "powerplan";

    public Guid TargetScheme { get; } = targetScheme;

    public string ChangeType => TypeName;
    public string Target => L.T("Active power plan");
    public string TargetValueDisplay => Describe(TargetScheme);

    public bool IsAvailable(out string? reason)
    {
        if (NativePower.GetFriendlyName(TargetScheme) is null)
        {
            reason = L.T("This power plan is not installed on this PC (common on Modern Standby laptops).");
            return false;
        }
        reason = null;
        return true;
    }

    public SettingSnapshot Capture()
    {
        var current = NativePower.GetActiveScheme();
        return new SettingSnapshot
        {
            ChangeType = TypeName,
            Target = Target,
            Existed = true,
            ValueKind = "guid",
            Value = current.ToString("D"),
            Properties = { ["name"] = NativePower.GetFriendlyName(current) ?? "" }
        };
    }

    public string CurrentValueDisplay() => Describe(NativePower.GetActiveScheme());
    public bool IsAtTarget() => NativePower.GetActiveScheme() == TargetScheme;
    public void Apply() => NativePower.SetActiveScheme(TargetScheme);

    internal static string Describe(Guid scheme) => NativePower.GetFriendlyName(scheme) is { Length: > 0 } n ? $"{n} ({scheme:D})" : scheme.ToString("D");
}

public static class NativePower
{
    public static Guid GetActiveScheme()
    {
        var rc = PowerGetActiveScheme(IntPtr.Zero, out var ptr);
        if (rc != 0) throw new Win32Exception((int)rc);
        try { return Marshal.PtrToStructure<Guid>(ptr); }
        finally { LocalFree(ptr); }
    }

    public static void SetActiveScheme(Guid scheme)
    {
        var rc = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        if (rc != 0) throw new Win32Exception((int)rc);
    }

    /// <summary>Null if the scheme does not exist.</summary>
    public static string? GetFriendlyName(Guid scheme)
    {
        uint size = 0;
        if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size) != 0 || size == 0) return null;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            return PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buffer, ref size) == 0
                ? Marshal.PtrToStringUni(buffer)
                : null;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);
    [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroupGuid, IntPtr settingGuid, IntPtr buffer, ref uint bufferSize);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr hMem);
}
