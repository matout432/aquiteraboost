using Aquitera.GameBooster.Core.Localization;
using System.Globalization;
using System.Text.Json;
using Aquitera.GameBooster.Core.Optimization;
using Microsoft.Win32;

namespace Aquitera.GameBooster.Optimizer;

public enum RegHive { CurrentUser, LocalMachine }

/// <summary>Sets one registry value. Always uses the 64-bit registry view.</summary>
public sealed class RegistryValueChange : ISettingChange
{
    public const string TypeName = "registry";

    public RegHive Hive { get; }
    public string KeyPath { get; }
    public string ValueName { get; }
    public RegistryValueKind Kind { get; }
    public object TargetValue { get; }

    /// <summary>
    /// What Windows uses when the value is absent, if that is documented. When it equals the target,
    /// an absent value already counts as "at target" and Aquitera writes nothing.
    /// </summary>
    public object? WindowsDefaultWhenAbsent { get; init; }

    public RegistryValueChange(RegHive hive, string keyPath, string valueName, RegistryValueKind kind, object targetValue)
    {
        if (kind is not (RegistryValueKind.DWord or RegistryValueKind.QWord or RegistryValueKind.String))
            throw new ArgumentException($"Target kind {kind} is not supported for changes", nameof(kind));
        Hive = hive;
        KeyPath = keyPath;
        ValueName = valueName;
        Kind = kind;
        TargetValue = RegistryValueCodec.Normalize(kind, targetValue);
    }

    public string ChangeType => TypeName;
    public string Target => $"{HiveName(Hive)}\\{KeyPath}\\{ValueName}";
    public string TargetValueDisplay => RegistryValueCodec.Display(Kind, TargetValue);

    public bool IsAvailable(out string? reason) { reason = null; return true; }

    public SettingSnapshot Capture()
    {
        using var root = OpenBase(Hive);
        using var key = root.OpenSubKey(KeyPath, writable: false);
        var snap = new SettingSnapshot
        {
            ChangeType = TypeName,
            Target = Target,
            Properties =
            {
                ["hive"] = Hive.ToString(),
                ["path"] = KeyPath,
                ["name"] = ValueName,
                ["keyExisted"] = (key is not null).ToString(CultureInfo.InvariantCulture),
            }
        };
        var value = key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null) { snap.Existed = false; return snap; }

        var kind = key!.GetValueKind(ValueName);
        snap.Existed = true;
        snap.ValueKind = kind.ToString();
        snap.Value = RegistryValueCodec.Encode(kind, value); // throws for unsupported kinds => apply is aborted
        return snap;
    }

    public string CurrentValueDisplay()
    {
        var (kind, value) = Read();
        if (value is not null) return RegistryValueCodec.Display(kind, value);
        return WindowsDefaultWhenAbsent is { } d ? L.F("(not set: Windows default {0})", RegistryValueCodec.Display(Kind, d)) : L.T("(not set)");
    }

    public bool IsAtTarget()
    {
        var (kind, value) = Read();
        if (value is null)
            return WindowsDefaultWhenAbsent is { } d &&
                   RegistryValueCodec.Encode(Kind, d) == RegistryValueCodec.Encode(Kind, TargetValue);
        return kind == Kind &&
               RegistryValueCodec.Encode(kind, value) == RegistryValueCodec.Encode(Kind, TargetValue);
    }

    public void Apply()
    {
        using var root = OpenBase(Hive);
        using var key = root.CreateSubKey(KeyPath, writable: true)
                        ?? throw new InvalidOperationException($"Could not open {HiveName(Hive)}\\{KeyPath} for writing");
        key.SetValue(ValueName, TargetValue, Kind);
    }

    private (RegistryValueKind Kind, object? Value) Read()
    {
        using var root = OpenBase(Hive);
        using var key = root.OpenSubKey(KeyPath, writable: false);
        var value = key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value is null ? (RegistryValueKind.Unknown, null) : (key!.GetValueKind(ValueName), value);
    }

    internal static RegistryKey OpenBase(RegHive hive) => RegistryKey.OpenBaseKey(
        hive == RegHive.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);

    internal static string HiveName(RegHive hive) => hive == RegHive.CurrentUser ? "HKCU" : "HKLM";
}

/// <summary>Lossless text encoding of registry values for backups.</summary>
public static class RegistryValueCodec
{
    public static string Encode(RegistryValueKind kind, object value) => kind switch
    {
        RegistryValueKind.DWord => ToInt32(value).ToString(CultureInfo.InvariantCulture),
        RegistryValueKind.QWord => ToInt64(value).ToString(CultureInfo.InvariantCulture),
        RegistryValueKind.String or RegistryValueKind.ExpandString => (string)value,
        RegistryValueKind.MultiString => JsonSerializer.Serialize((string[])value),
        RegistryValueKind.Binary => Convert.ToBase64String((byte[])value),
        _ => throw new NotSupportedException($"Registry value kind {kind} cannot be backed up safely")
    };

    public static object Decode(RegistryValueKind kind, string text) => kind switch
    {
        RegistryValueKind.DWord => int.Parse(text, CultureInfo.InvariantCulture),
        RegistryValueKind.QWord => long.Parse(text, CultureInfo.InvariantCulture),
        RegistryValueKind.String or RegistryValueKind.ExpandString => text,
        RegistryValueKind.MultiString => JsonSerializer.Deserialize<string[]>(text) ?? [],
        RegistryValueKind.Binary => Convert.FromBase64String(text),
        _ => throw new NotSupportedException($"Registry value kind {kind} cannot be restored")
    };

    public static object Normalize(RegistryValueKind kind, object value) => Decode(kind, Encode(kind, value));

    public static string Display(RegistryValueKind kind, object value) => kind switch
    {
        RegistryValueKind.DWord => $"{unchecked((uint)ToInt32(value))} (DWORD)",
        RegistryValueKind.QWord => $"{ToInt64(value)} (QWORD)",
        RegistryValueKind.String or RegistryValueKind.ExpandString => $"\"{value}\"",
        _ => Encode(kind, value)
    };

    private static int ToInt32(object v) => v switch
    {
        int i => i,
        uint u => unchecked((int)u),
        long l => checked((int)l),
        _ => Convert.ToInt32(v, CultureInfo.InvariantCulture)
    };

    private static long ToInt64(object v) => v switch
    {
        long l => l,
        ulong u => unchecked((long)u),
        int i => i,
        _ => Convert.ToInt64(v, CultureInfo.InvariantCulture)
    };
}
