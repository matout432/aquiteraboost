using Aquitera.GameBooster.Backup;
using Aquitera.GameBooster.Core.History;
using Aquitera.GameBooster.Core.Optimization;
using Aquitera.GameBooster.Optimizer;
using Microsoft.Win32;

namespace Aquitera.GameBooster.Tests;

public class ExecutorTests
{
    private static OptimizationDefinition Opt(bool admin = false, params ISettingChange[] changes) => new()
    {
        Id = "test.opt",
        Title = "Test optimization",
        Description = "d",
        Explanation = "e",
        Category = OptimizationCategory.Gaming,
        Risk = RiskLevel.Safe,
        EstimatedImpact = "none",
        RequiresAdmin = admin,
        Changes = changes,
    };

    private static (TransactionalExecutor Exec, JournalStore Store, InMemoryHistory History) Create(TempDir dir, bool elevated = true)
    {
        var store = new JournalStore(dir.Path);
        var history = new InMemoryHistory();
        return (new TransactionalExecutor(store, new TestRestorer(new SnapshotRestorer()), history, () => elevated), store, history);
    }

    [Fact]
    public void Apply_then_restore_returns_registry_to_original_state()
    {
        using var sb = new RegistrySandbox();
        using var dir = new TempDir();
        sb.Set("A", 5, RegistryValueKind.DWord);
        var (exec, store, history) = Create(dir);
        var opt = Opt(false,
            new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "A", RegistryValueKind.DWord, 1),
            new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "B", RegistryValueKind.String, "on"));

        Assert.Equal(OptimizationState.NotApplied, exec.Evaluate(opt, out _));
        var result = exec.Apply(opt);
        Assert.True(result.Success, result.Message);
        Assert.Equal(OptimizationState.Applied, exec.Evaluate(opt, out _));
        Assert.Equal(JournalStatus.Applied, store.Load(result.JournalId!)!.Status);

        var journal = exec.GetRestorableJournal(opt.Id);
        Assert.NotNull(journal);
        var restore = exec.Restore(journal!.Id);
        Assert.True(restore.Success, restore.Message);

        Assert.Equal(5, sb.Get("A").Value);
        Assert.Null(sb.Get("B").Value);
        Assert.Equal(JournalStatus.Restored, store.Load(journal.Id)!.Status);
        Assert.Null(exec.GetRestorableJournal(opt.Id));
        Assert.Equal(new[] { HistoryAction.Applied, HistoryAction.Restored }, history.Entries.Select(e => e.Action));
    }

    [Fact]
    public void Failure_mid_apply_rolls_back_changes_already_made()
    {
        using var sb = new RegistrySandbox();
        using var dir = new TempDir();
        sb.Set("A", 5, RegistryValueKind.DWord);
        var (exec, store, history) = Create(dir);
        var opt = Opt(false,
            new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "A", RegistryValueKind.DWord, 1),
            new ThrowingChange());

        var result = exec.Apply(opt);

        Assert.False(result.Success);
        Assert.Equal(5, sb.Get("A").Value); // first change was undone
        Assert.Equal(JournalStatus.RolledBack, store.Load(result.JournalId!)!.Status);
        Assert.Equal(HistoryAction.ApplyFailedRolledBack, history.Entries.Single().Action);
    }

    [Fact]
    public void Verification_failure_rolls_back()
    {
        using var sb = new RegistrySandbox();
        using var dir = new TempDir();
        var (exec, _, _) = Create(dir);
        var opt = Opt(false,
            new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "A", RegistryValueKind.DWord, 1),
            new IneffectiveChange());

        var result = exec.Apply(opt);

        Assert.False(result.Success);
        Assert.Contains("Verification failed", result.Message);
        Assert.Null(sb.Get("A").Value);
        Assert.False(sb.KeyExists());
    }

    [Fact]
    public void Interrupted_apply_is_rolled_back_at_startup()
    {
        using var sb = new RegistrySandbox();
        using var dir = new TempDir();
        sb.Set("A", 5, RegistryValueKind.DWord);
        var change = new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "A", RegistryValueKind.DWord, 1);

        // Reproduce a crash: journal written with InProgress, change applied, process died before commit.
        var store = new JournalStore(dir.Path);
        var journal = new ChangeJournal { OptimizationId = "test.opt", OptimizationTitle = "t", CreatedUtc = DateTime.UtcNow, Status = JournalStatus.InProgress };
        journal.Originals.Add(change.Capture());
        store.Save(journal);
        change.Apply();
        Assert.Equal(1, sb.Get("A").Value);

        var (exec, _, history) = Create(dir);
        var results = exec.RecoverInterrupted();

        Assert.Single(results);
        Assert.True(results[0].Success);
        Assert.Equal(5, sb.Get("A").Value);
        Assert.Equal(JournalStatus.RolledBack, store.Load(journal.Id)!.Status);
        Assert.Equal(HistoryAction.RecoveredInterrupted, history.Entries.Single().Action);
        Assert.Empty(exec.RecoverInterrupted()); // idempotent
    }

    [Fact]
    public void Admin_optimization_is_refused_without_elevation_and_changes_nothing()
    {
        using var sb = new RegistrySandbox();
        using var dir = new TempDir();
        var (exec, store, _) = Create(dir, elevated: false);
        var opt = Opt(true, new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "A", RegistryValueKind.DWord, 1));

        var result = exec.Apply(opt);

        Assert.False(result.Success);
        Assert.Null(sb.Get("A").Value);
        Assert.Empty(store.LoadAll().Journals);
    }

    [Fact]
    public void Already_applied_creates_no_backup()
    {
        using var sb = new RegistrySandbox();
        using var dir = new TempDir();
        sb.Set("A", 1, RegistryValueKind.DWord);
        var (exec, store, _) = Create(dir);
        var opt = Opt(false, new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "A", RegistryValueKind.DWord, 1));

        var result = exec.Apply(opt);

        Assert.True(result.Success);
        Assert.Null(result.JournalId);
        Assert.Empty(store.LoadAll().Journals);
    }

    [Fact]
    public void Tampered_journal_is_reported_as_corrupt()
    {
        using var dir = new TempDir();
        var store = new JournalStore(dir.Path);
        var journal = new ChangeJournal { OptimizationId = "x", CreatedUtc = DateTime.UtcNow, Status = JournalStatus.Applied };
        store.Save(journal);

        var file = Directory.GetFiles(dir.Path, "*.journal.json").Single();
        File.WriteAllText(file, File.ReadAllText(file).Replace("Applied", "Restored"));

        var loaded = store.LoadAll();
        Assert.Empty(loaded.Journals);
        Assert.Single(loaded.CorruptFiles);
    }

    [Fact]
    public void Partial_state_is_detected()
    {
        using var sb = new RegistrySandbox();
        using var dir = new TempDir();
        sb.Set("A", 1, RegistryValueKind.DWord);
        var (exec, _, _) = Create(dir);
        var opt = Opt(false,
            new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "A", RegistryValueKind.DWord, 1),
            new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "B", RegistryValueKind.DWord, 1));
        Assert.Equal(OptimizationState.Partial, exec.Evaluate(opt, out _));
    }
}
