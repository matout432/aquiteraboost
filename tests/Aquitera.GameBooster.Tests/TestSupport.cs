using Aquitera.GameBooster.Core.History;
using Aquitera.GameBooster.Core.Optimization;
using Microsoft.Win32;

namespace Aquitera.GameBooster.Tests;

/// <summary>A unique HKCU key per test, deleted on dispose. Never touches real Windows settings.</summary>
public sealed class RegistrySandbox : IDisposable
{
    public const string Root = @"Software\Aquitera.GameBooster.Tests";
    public string KeyPath { get; } = $@"{Root}\{Guid.NewGuid():N}";

    public void Set(string name, object value, RegistryValueKind kind)
    {
        using var k = Registry.CurrentUser.CreateSubKey(KeyPath, true);
        k.SetValue(name, value, kind);
    }

    public (object? Value, RegistryValueKind Kind) Get(string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(KeyPath);
        var v = k?.GetValue(name);
        return (v, v is null ? RegistryValueKind.Unknown : k!.GetValueKind(name));
    }

    public bool KeyExists()
    {
        using var k = Registry.CurrentUser.OpenSubKey(KeyPath);
        return k is not null;
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(KeyPath, throwOnMissingSubKey: false);
        using var root = Registry.CurrentUser.OpenSubKey(Root);
        if (root is { SubKeyCount: 0, ValueCount: 0 })
        {
            root.Dispose();
            Registry.CurrentUser.DeleteSubKey(Root, throwOnMissingSubKey: false);
        }
    }
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aquitera-tests-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch (IOException) { } }
}

public sealed class InMemoryHistory : IOptimizationHistory
{
    public List<HistoryEntry> Entries { get; } = [];
    public void Record(HistoryEntry entry) => Entries.Add(entry);
    public IReadOnlyList<HistoryEntry> GetRecent(int count) => Entries.AsEnumerable().Reverse().Take(count).ToList();
}

/// <summary>Test double: a change whose Apply throws, to force a rollback.</summary>
public sealed class ThrowingChange : ISettingChange
{
    public string ChangeType => "test-throwing";
    public string Target => "test:throwing";
    public string TargetValueDisplay => "n/a";
    public bool IsAvailable(out string? reason) { reason = null; return true; }
    public SettingSnapshot Capture() => new() { ChangeType = ChangeType, Target = Target };
    public string CurrentValueDisplay() => "n/a";
    public bool IsAtTarget() => false;
    public void Apply() => throw new UnauthorizedAccessException("simulated access denied");
}

/// <summary>Test double: Apply "succeeds" but the value never reaches the target (e.g. policy override).</summary>
public sealed class IneffectiveChange : ISettingChange
{
    public string ChangeType => "test-ineffective";
    public string Target => "test:ineffective";
    public string TargetValueDisplay => "n/a";
    public bool IsAvailable(out string? reason) { reason = null; return true; }
    public SettingSnapshot Capture() => new() { ChangeType = ChangeType, Target = Target };
    public string CurrentValueDisplay() => "n/a";
    public bool IsAtTarget() => false;
    public void Apply() { }
}

/// <summary>Delegates to the real restorer and ignores the test-double snapshot types.</summary>
public sealed class TestRestorer(ISnapshotRestorer inner) : ISnapshotRestorer
{
    public void Restore(SettingSnapshot snapshot)
    {
        if (snapshot.ChangeType.StartsWith("test-", StringComparison.Ordinal)) return;
        inner.Restore(snapshot);
    }
}
