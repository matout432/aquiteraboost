using Aquitera.GameBooster.Core.Localization;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Aquitera.GameBooster.Core.Optimization;

namespace Aquitera.GameBooster.Optimizer;

public enum AccessibilityFeature { StickyKeys, FilterKeys, ToggleKeys }

/// <summary>
/// Mouse and accessibility settings through SystemParametersInfo, the API the Mouse and Accessibility
/// settings pages use: changes apply immediately (no sign-out) and are persisted to the user profile.
/// Abstracted so tests never touch the real mouse or keyboard settings.
/// </summary>
public interface ISystemParameters
{
    /// <summary>{ threshold1, threshold2, acceleration } — acceleration 0 means "Enhance pointer precision" off.</summary>
    int[] GetMouse();
    void SetMouse(int[] values);
    uint GetAccessibilityFlags(AccessibilityFeature feature);
    void SetAccessibilityFlags(AccessibilityFeature feature, uint flags);
}

public sealed class Win32SystemParameters : ISystemParameters
{
    public static readonly Win32SystemParameters Instance = new();

    private const uint SPI_GETMOUSE = 0x0003, SPI_SETMOUSE = 0x0004;
    private const uint SPI_GETFILTERKEYS = 0x0032, SPI_SETFILTERKEYS = 0x0033;
    private const uint SPI_GETTOGGLEKEYS = 0x0034, SPI_SETTOGGLEKEYS = 0x0035;
    private const uint SPI_GETSTICKYKEYS = 0x003A, SPI_SETSTICKYKEYS = 0x003B;
    private const uint SPIF_UPDATEINIFILE_SENDCHANGE = 0x01 | 0x02;

    public int[] GetMouse()
    {
        var v = new int[3];
        Check(SystemParametersInfo(SPI_GETMOUSE, 0, v, 0));
        return v;
    }

    public void SetMouse(int[] values)
    {
        if (values.Length != 3) throw new ArgumentException("Three values expected", nameof(values));
        Check(SystemParametersInfo(SPI_SETMOUSE, 0, (int[])values.Clone(), SPIF_UPDATEINIFILE_SENDCHANGE));
    }

    public uint GetAccessibilityFlags(AccessibilityFeature feature)
    {
        switch (feature)
        {
            case AccessibilityFeature.FilterKeys:
                var fk = new FILTERKEYS { cbSize = (uint)Marshal.SizeOf<FILTERKEYS>() };
                Check(SystemParametersInfo(SPI_GETFILTERKEYS, fk.cbSize, ref fk, 0));
                return fk.dwFlags;
            default:
                var sk = new FLAGSTRUCT { cbSize = (uint)Marshal.SizeOf<FLAGSTRUCT>() };
                Check(SystemParametersInfo(feature == AccessibilityFeature.StickyKeys ? SPI_GETSTICKYKEYS : SPI_GETTOGGLEKEYS, sk.cbSize, ref sk, 0));
                return sk.dwFlags;
        }
    }

    public void SetAccessibilityFlags(AccessibilityFeature feature, uint flags)
    {
        switch (feature)
        {
            case AccessibilityFeature.FilterKeys:
                // Read first so the timing fields are preserved; only the flags change.
                var fk = new FILTERKEYS { cbSize = (uint)Marshal.SizeOf<FILTERKEYS>() };
                Check(SystemParametersInfo(SPI_GETFILTERKEYS, fk.cbSize, ref fk, 0));
                fk.dwFlags = flags;
                Check(SystemParametersInfo(SPI_SETFILTERKEYS, fk.cbSize, ref fk, SPIF_UPDATEINIFILE_SENDCHANGE));
                break;
            default:
                var sk = new FLAGSTRUCT { cbSize = (uint)Marshal.SizeOf<FLAGSTRUCT>(), dwFlags = flags };
                Check(SystemParametersInfo(feature == AccessibilityFeature.StickyKeys ? SPI_SETSTICKYKEYS : SPI_SETTOGGLEKEYS, sk.cbSize, ref sk, SPIF_UPDATEINIFILE_SENDCHANGE));
                break;
        }
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    /// <summary>STICKYKEYS and TOGGLEKEYS share this layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FLAGSTRUCT { public uint cbSize; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILTERKEYS { public uint cbSize; public uint dwFlags; public uint iWaitMSec; public uint iDelayMSec; public uint iRepeatMSec; public uint iBounceMSec; }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, [In, Out] int[] value, uint winIni);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref FLAGSTRUCT value, uint winIni);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref FILTERKEYS value, uint winIni);
}

/// <summary>Turns off "Enhance pointer precision" (Settings > Bluetooth &amp; devices > Mouse > Additional mouse settings).</summary>
public sealed class MouseAccelerationChange(ISystemParameters? parameters = null) : ISettingChange
{
    public const string TypeName = "mouse";
    private readonly ISystemParameters _p = parameters ?? Win32SystemParameters.Instance;

    public string ChangeType => TypeName;
    public string Target => L.T("Enhance pointer precision (mouse acceleration)");
    public string TargetValueDisplay => L.T("Off");

    public bool IsAvailable(out string? reason) { reason = null; return true; }

    public SettingSnapshot Capture()
    {
        var v = _p.GetMouse();
        return new SettingSnapshot
        {
            ChangeType = TypeName,
            Target = Target,
            Existed = true,
            ValueKind = "int3",
            Value = Encode(v),
        };
    }

    public string CurrentValueDisplay()
    {
        var v = _p.GetMouse();
        return v[2] == 0 ? L.T("Off") : L.F("On (thresholds {0}/{1})", v[0], v[1]);
    }

    public bool IsAtTarget() => _p.GetMouse()[2] == 0;

    /// <summary>Same values the Mouse control panel writes when the box is unticked.</summary>
    public void Apply() => _p.SetMouse([0, 0, 0]);

    public static string Encode(int[] v) => string.Join(",", v.Select(i => i.ToString(CultureInfo.InvariantCulture)));
    public static int[] Decode(string s) => s.Split(',').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
}

/// <summary>
/// Turns off only the keyboard <b>shortcut</b> of an accessibility feature (Shift ×5 for Sticky Keys,
/// holding right Shift 8 s for Filter Keys, Num Lock 5 s for Toggle Keys), which opens a dialog and
/// takes focus away from a full-screen game. The feature itself, if the user turned it on, stays on.
/// </summary>
public sealed class AccessibilityHotkeyChange(AccessibilityFeature feature, ISystemParameters? parameters = null) : ISettingChange
{
    public const string TypeName = "accessibility";

    /// <summary>SKF_HOTKEYACTIVE, FKF_HOTKEYACTIVE and TKF_HOTKEYACTIVE all use bit 0x4.</summary>
    public const uint HotkeyActive = 0x4;

    private readonly ISystemParameters _p = parameters ?? Win32SystemParameters.Instance;
    public AccessibilityFeature Feature { get; } = feature;

    public string ChangeType => TypeName;

    public string Target => Feature switch
    {
        AccessibilityFeature.StickyKeys => L.T("Sticky Keys shortcut (press Shift 5 times)"),
        AccessibilityFeature.FilterKeys => L.T("Filter Keys shortcut (hold right Shift 8 seconds)"),
        _ => L.T("Toggle Keys shortcut (hold Num Lock 5 seconds)"),
    };

    public string TargetValueDisplay => L.T("Shortcut off");

    public bool IsAvailable(out string? reason) { reason = null; return true; }

    public SettingSnapshot Capture() => new()
    {
        ChangeType = TypeName,
        Target = Target,
        Existed = true,
        ValueKind = "flags",
        Value = _p.GetAccessibilityFlags(Feature).ToString(CultureInfo.InvariantCulture),
        Properties = { ["feature"] = Feature.ToString() },
    };

    public string CurrentValueDisplay() =>
        (_p.GetAccessibilityFlags(Feature) & HotkeyActive) != 0 ? L.T("Shortcut on") : L.T("Shortcut off");

    public bool IsAtTarget() => (_p.GetAccessibilityFlags(Feature) & HotkeyActive) == 0;

    public void Apply() => _p.SetAccessibilityFlags(Feature, _p.GetAccessibilityFlags(Feature) & ~HotkeyActive);
}
