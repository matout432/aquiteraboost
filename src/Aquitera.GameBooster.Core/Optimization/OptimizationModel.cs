namespace Aquitera.GameBooster.Core.Optimization;

public enum RiskLevel { Safe, Low, Medium, High }

public enum OptimizationCategory { Gaming, Performance, Background, Startup, Power, Graphics, Privacy, Maintenance, Audio, Input, Network }

public enum OptimizationState { NotApplied, Applied, Partial, Unavailable }

/// <summary>Preset groups. Custom = the user picks individual optimizations.</summary>
public enum OptimizationMode { Safe, Balanced, Advanced, Custom }

/// <summary>
/// A serialisable record of one setting's value BEFORE Aquitera changed it.
/// It holds everything needed to restore the setting without access to the catalog,
/// so a backup stays restorable even if a later version removes the optimization.
/// </summary>
public sealed class SettingSnapshot
{
    public string ChangeType { get; set; } = "";
    public string Target { get; set; } = "";
    public bool Existed { get; set; }
    public string? ValueKind { get; set; }
    public string? Value { get; set; }
    public Dictionary<string, string> Properties { get; set; } = new();
}

/// <summary>One concrete, reversible system setting change (a registry value, the active power plan, ...).</summary>
public interface ISettingChange
{
    string ChangeType { get; }

    /// <summary>Human-readable unique location, e.g. HKCU\Software\...\ValueName.</summary>
    string Target { get; }

    string TargetValueDisplay { get; }

    bool IsAvailable(out string? reason);

    /// <summary>Reads the current configuration so it can be restored later.</summary>
    SettingSnapshot Capture();

    string CurrentValueDisplay();

    bool IsAtTarget();

    void Apply();
}

/// <summary>Restores a setting from a snapshot and verifies the result.</summary>
public interface ISnapshotRestorer
{
    void Restore(SettingSnapshot snapshot);
}

public sealed class OptimizationDefinition
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }

    /// <summary>Why this helps, what it costs, and where the setting is documented.</summary>
    public required string Explanation { get; init; }

    public required OptimizationCategory Category { get; init; }
    public required RiskLevel Risk { get; init; }

    /// <summary>An ESTIMATE. Never shown as a measured gain.</summary>
    public required string EstimatedImpact { get; init; }

    public string Compatibility { get; init; } = "Windows 10 / Windows 11";
    public bool RequiresAdmin { get; init; }
    public bool RequiresRestart { get; init; }
    public IReadOnlyList<OptimizationMode> Modes { get; init; } = [];
    public required IReadOnlyList<ISettingChange> Changes { get; init; }
}

public sealed record OperationResult(bool Success, string OptimizationId, string? JournalId, string Message);
