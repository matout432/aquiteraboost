using Aquitera.GameBooster.Core.Localization;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using Aquitera.GameBooster.Core.Optimization;

namespace Aquitera.GameBooster.Optimizer;

/// <summary>Reads TCP/IP global settings through CIM and changes them with netsh (Microsoft's documented tool).</summary>
public interface ITcpGlobalBackend
{
    /// <summary>Current numeric value per scope (TCP setting template, or "Global"). Empty if unreadable.</summary>
    IReadOnlyDictionary<string, int> Read(string parameter);

    /// <summary>Runs "netsh int tcp set global parameter=token". Throws on failure.</summary>
    void Set(string parameter, string token);
}

public sealed class NetshTcpBackend : ITcpGlobalBackend
{
    public static readonly NetshTcpBackend Instance = new();

    public IReadOnlyDictionary<string, int> Read(string parameter)
    {
        var result = new Dictionary<string, int>();
        var scope = new ManagementScope(@"root\StandardCimv2");
        switch (parameter)
        {
            case TcpGlobalChange.AutoTuning:
                using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT SettingName, AutoTuningLevelLocal FROM MSFT_NetTCPSetting")))
                    foreach (ManagementObject o in s.Get())
                        using (o)
                            if (o["AutoTuningLevelLocal"] is { } v) // the "Automatic" template has no value
                                result[(string)o["SettingName"]] = Convert.ToInt32(v, CultureInfo.InvariantCulture);
                break;
            case TcpGlobalChange.Rss:
                using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT ReceiveSideScaling FROM MSFT_NetOffloadGlobalSetting")))
                    foreach (ManagementObject o in s.Get())
                        using (o)
                            if (o["ReceiveSideScaling"] is { } v)
                                result["Global"] = Convert.ToInt32(v, CultureInfo.InvariantCulture);
                break;
            default:
                throw new ArgumentException($"Unknown TCP parameter '{parameter}'", nameof(parameter));
        }
        return result;
    }

    public void Set(string parameter, string token)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "int", "tcp", "set", "global", $"{parameter}={token}" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("netsh did not start");
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        if (!p.WaitForExit(15000)) { p.Kill(); throw new TimeoutException("netsh did not finish in 15 s"); }
        if (p.ExitCode != 0) throw new InvalidOperationException($"netsh failed (exit code {p.ExitCode}): {output.Trim()}");
    }
}

/// <summary>
/// Puts a TCP/IP global setting back to its Windows default. Used only for settings that "optimizer"
/// tools commonly disable although Microsoft recommends leaving them on. If the TCP templates disagree
/// with each other, the setting is reported unavailable: one netsh command could not restore a mixed state.
/// </summary>
public sealed class TcpGlobalChange : ISettingChange
{
    public const string TypeName = "tcpglobal";
    public const string AutoTuning = "autotuninglevel";
    public const string Rss = "rss";

    private static readonly IReadOnlyDictionary<int, string> AutoTuningTokens = new Dictionary<int, string>
    {
        [0] = "disabled", [1] = "highlyrestricted", [2] = "restricted", [3] = "normal", [4] = "experimental",
    };

    private static readonly IReadOnlyDictionary<int, string> RssTokens = new Dictionary<int, string>
    {
        [0] = "disabled", [1] = "enabled",
    };

    private readonly ITcpGlobalBackend _backend;
    private readonly IReadOnlyDictionary<int, string> _tokens;

    private TcpGlobalChange(string parameter, int target, string label, ITcpGlobalBackend? backend)
    {
        Parameter = parameter;
        TargetValue = target;
        Target = label;
        _backend = backend ?? NetshTcpBackend.Instance;
        _tokens = parameter == AutoTuning ? AutoTuningTokens : RssTokens;
    }

    public static TcpGlobalChange AutoTuningNormal(ITcpGlobalBackend? backend = null) =>
        new(AutoTuning, 3, L.T("TCP receive window auto-tuning"), backend);

    public static TcpGlobalChange ReceiveSideScalingEnabled(ITcpGlobalBackend? backend = null) =>
        new(Rss, 1, L.T("Receive Side Scaling (RSS)"), backend);

    /// <summary>Used by the restorer: the target is irrelevant, only the parameter matters.</summary>
    public static TcpGlobalChange ForParameter(string parameter, ITcpGlobalBackend? backend = null) => parameter switch
    {
        AutoTuning => AutoTuningNormal(backend),
        Rss => ReceiveSideScalingEnabled(backend),
        _ => throw new NotSupportedException($"Unknown TCP parameter '{parameter}' in backup"),
    };

    public string Parameter { get; }
    public int TargetValue { get; }
    public string ChangeType => TypeName;
    public string Target { get; }
    public string TargetValueDisplay => L.F("{0} (Windows default)", _tokens[TargetValue]);

    public bool IsAvailable(out string? reason)
    {
        var values = _backend.Read(Parameter);
        if (values.Count == 0) { reason = L.T("This setting could not be read on this PC."); return false; }
        if (values.Values.Distinct().Count() > 1)
        {
            reason = L.F("The TCP templates use different values ({0}); Aquitera will not overwrite a custom configuration.", Describe(values));
            return false;
        }
        if (!_tokens.ContainsKey(values.Values.First())) { reason = L.F("Unrecognised value {0}.", values.Values.First()); return false; }
        reason = null;
        return true;
    }

    public SettingSnapshot Capture()
    {
        if (!IsAvailable(out var reason)) throw new InvalidOperationException(reason);
        var value = _backend.Read(Parameter).Values.First();
        return new SettingSnapshot
        {
            ChangeType = TypeName,
            Target = Target,
            Existed = true,
            ValueKind = "int",
            Value = value.ToString(CultureInfo.InvariantCulture),
            Properties = { ["parameter"] = Parameter, ["token"] = _tokens[value] },
        };
    }

    public string CurrentValueDisplay() => Describe(_backend.Read(Parameter));

    public bool IsAtTarget()
    {
        var values = _backend.Read(Parameter);
        return values.Count > 0 && values.Values.All(v => v == TargetValue);
    }

    public void Apply() => SetTo(TargetValue);

    /// <summary>Sets the value and verifies every scope reads it back.</summary>
    public void SetTo(int value)
    {
        if (!_tokens.TryGetValue(value, out var token)) throw new ArgumentOutOfRangeException(nameof(value));
        _backend.Set(Parameter, token);
        var back = _backend.Read(Parameter);
        if (back.Count == 0 || back.Values.Any(v => v != value))
            throw new InvalidOperationException($"Verification failed: {Target} reads {Describe(back)} after setting {token}");
    }

    private string Describe(IReadOnlyDictionary<string, int> values)
    {
        if (values.Count == 0) return L.T("unreadable");
        var distinct = values.Values.Distinct().ToList();
        return distinct.Count == 1
            ? Token(distinct[0])
            : string.Join(", ", values.Select(kv => $"{kv.Key}: {Token(kv.Value)}"));
    }

    private string Token(int v) => _tokens.TryGetValue(v, out var t) ? t : v.ToString(CultureInfo.InvariantCulture);
}
