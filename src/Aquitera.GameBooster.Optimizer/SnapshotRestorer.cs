using System.Globalization;
using System.Security.Principal;
using Aquitera.GameBooster.Core.Optimization;
using Microsoft.Win32;

namespace Aquitera.GameBooster.Optimizer;

/// <summary>Restores a captured setting and verifies it reads back exactly as captured.</summary>
public sealed class SnapshotRestorer(ISystemParameters? parameters = null, ITcpGlobalBackend? tcp = null) : ISnapshotRestorer
{
    private readonly ISystemParameters _parameters = parameters ?? Win32SystemParameters.Instance;
    private readonly ITcpGlobalBackend _tcp = tcp ?? NetshTcpBackend.Instance;

    public void Restore(SettingSnapshot s)
    {
        switch (s.ChangeType)
        {
            case RegistryValueChange.TypeName: RestoreRegistry(s); break;
            case PowerPlanChange.TypeName: RestorePowerPlan(s); break;
            case MouseAccelerationChange.TypeName: RestoreMouse(s); break;
            case AccessibilityHotkeyChange.TypeName: RestoreAccessibility(s); break;
            case TcpGlobalChange.TypeName:
                TcpGlobalChange.ForParameter(s.Properties["parameter"], _tcp).SetTo(int.Parse(s.Value!, CultureInfo.InvariantCulture));
                break;
            default: throw new NotSupportedException($"Unknown change type '{s.ChangeType}' in backup");
        }
    }

    private void RestoreMouse(SettingSnapshot s)
    {
        var original = MouseAccelerationChange.Decode(s.Value!);
        _parameters.SetMouse(original);
        if (!_parameters.GetMouse().SequenceEqual(original))
            throw new InvalidOperationException($"Verification failed after restoring {s.Target}");
    }

    private void RestoreAccessibility(SettingSnapshot s)
    {
        var feature = Enum.Parse<AccessibilityFeature>(s.Properties["feature"]);
        var original = uint.Parse(s.Value!, CultureInfo.InvariantCulture);
        _parameters.SetAccessibilityFlags(feature, original);
        if (_parameters.GetAccessibilityFlags(feature) != original)
            throw new InvalidOperationException($"Verification failed after restoring {s.Target}");
    }

    private static void RestoreRegistry(SettingSnapshot s)
    {
        var hive = Enum.Parse<RegHive>(s.Properties["hive"]);
        var path = s.Properties["path"];
        var name = s.Properties["name"];
        using var root = RegistryValueChange.OpenBase(hive);

        if (s.Existed)
        {
            var kind = Enum.Parse<RegistryValueKind>(s.ValueKind!);
            using (var key = root.CreateSubKey(path, writable: true))
                key.SetValue(name, RegistryValueCodec.Decode(kind, s.Value!), kind);

            using var check = root.OpenSubKey(path, false);
            var back = check?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (back is null || check!.GetValueKind(name) != kind || RegistryValueCodec.Encode(kind, back) != s.Value)
                throw new InvalidOperationException($"Verification failed after restoring {s.Target}");
            return;
        }

        // The value did not exist before: remove it, and remove the key too if we created it and it is now empty.
        using (var key = root.OpenSubKey(path, writable: true))
            key?.DeleteValue(name, throwOnMissingValue: false);

        var keyExisted = !s.Properties.TryGetValue("keyExisted", out var ke) ||
                         bool.Parse(ke);
        if (!keyExisted)
        {
            bool empty;
            using (var k = root.OpenSubKey(path, false))
                empty = k is not null && k.ValueCount == 0 && k.SubKeyCount == 0;
            if (empty) root.DeleteSubKey(path, throwOnMissingSubKey: false);
        }

        using var verify = root.OpenSubKey(path, false);
        if (verify?.GetValue(name) is not null)
            throw new InvalidOperationException($"Verification failed: {s.Target} still exists after restore");
    }

    private static void RestorePowerPlan(SettingSnapshot s)
    {
        var scheme = Guid.Parse(s.Value!, CultureInfo.InvariantCulture);
        if (NativePower.GetFriendlyName(scheme) is null)
            throw new InvalidOperationException($"The original power plan {scheme:D} no longer exists; select a plan manually in Control Panel > Power Options.");
        NativePower.SetActiveScheme(scheme);
        if (NativePower.GetActiveScheme() != scheme)
            throw new InvalidOperationException("Verification failed: the original power plan is not active after restore");
    }
}

public static class Elevation
{
    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
