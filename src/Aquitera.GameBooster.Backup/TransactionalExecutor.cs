using Aquitera.GameBooster.Core.Localization;
using Aquitera.GameBooster.Core.History;
using Aquitera.GameBooster.Core.Optimization;

namespace Aquitera.GameBooster.Backup;

/// <summary>
/// Applies optimizations as transactions:
/// 1. capture every original value; abort with no change if any capture fails;
/// 2. persist the journal (write-ahead) BEFORE touching the system;
/// 3. apply each change, then verify every change reads back at target;
/// 4. on any failure, restore all originals in reverse order.
/// An InProgress journal found at startup means the process died mid-apply:
/// <see cref="RecoverInterrupted"/> restores its originals.
/// </summary>
public sealed class TransactionalExecutor(
    JournalStore store,
    ISnapshotRestorer restorer,
    IOptimizationHistory? history,
    Func<bool> isElevated)
{
    private readonly object _gate = new();

    public OptimizationState Evaluate(OptimizationDefinition opt, out string? reason)
    {
        reason = null;
        foreach (var c in opt.Changes)
        {
            if (!c.IsAvailable(out var r)) { reason = r; return OptimizationState.Unavailable; }
        }

        var atTarget = 0;
        foreach (var c in opt.Changes)
        {
            try { if (c.IsAtTarget()) atTarget++; }
            catch (Exception ex) { reason = L.F("Cannot read {0}: {1}", c.Target, ex.Message); return OptimizationState.Unavailable; }
        }
        return atTarget == 0 ? OptimizationState.NotApplied
             : atTarget == opt.Changes.Count ? OptimizationState.Applied
             : OptimizationState.Partial;
    }

    public OperationResult Apply(OptimizationDefinition opt)
    {
        lock (_gate)
        {
            if (opt.RequiresAdmin && !isElevated())
                return new(false, opt.Id, null, L.T("Administrator rights are required. Restart Aquitera as administrator to apply this optimization. Nothing was changed."));

            var state = Evaluate(opt, out var reason);
            if (state == OptimizationState.Unavailable)
                return new(false, opt.Id, null, L.F("Unavailable on this PC: {0} Nothing was changed.", reason));
            if (state == OptimizationState.Applied)
                return new(true, opt.Id, null, L.T("Already at the recommended configuration. Nothing was changed."));

            var journal = new ChangeJournal
            {
                OptimizationId = opt.Id,
                OptimizationTitle = opt.Title,
                CreatedUtc = DateTime.UtcNow,
                Status = JournalStatus.InProgress,
            };
            try
            {
                foreach (var c in opt.Changes) journal.Originals.Add(c.Capture());
                store.Save(journal); // write-ahead: originals are on disk before any change
            }
            catch (Exception ex)
            {
                return new(false, opt.Id, null, L.F("Could not back up the current settings ({0}). Nothing was changed.", ex.Message));
            }

            try
            {
                foreach (var c in opt.Changes) c.Apply();
                var notAtTarget = opt.Changes.Where(c => !c.IsAtTarget()).Select(c => c.Target).ToList();
                if (notAtTarget.Count > 0)
                    throw new InvalidOperationException("Verification failed for: " + string.Join(", ", notAtTarget));
            }
            catch (Exception ex)
            {
                var errors = RestoreAll(journal);
                journal.Status = errors.Count == 0 ? JournalStatus.RolledBack : JournalStatus.RestoreFailed;
                journal.Error = errors.Count == 0 ? ex.Message : $"{ex.Message} | Rollback errors: {string.Join("; ", errors)}";
                store.Save(journal);
                Record(journal, errors.Count == 0 ? HistoryAction.ApplyFailedRolledBack : HistoryAction.ApplyFailedRollbackIncomplete, journal.Error);
                return new(false, opt.Id, journal.Id, errors.Count == 0
                    ? L.F("Failed and fully rolled back: {0}", ex.Message)
                    : L.F("Failed, and the rollback was incomplete: {0}. Use Backup & Restore to retry.", journal.Error));
            }

            journal.Status = JournalStatus.Applied;
            store.Save(journal);
            var details = string.Join("; ", opt.Changes.Select(c => $"{c.Target} = {c.TargetValueDisplay}"));
            Record(journal, HistoryAction.Applied, details);
            return new(true, opt.Id, journal.Id, opt.RequiresRestart
                ? L.T("Applied and verified. Restart Windows for it to take effect.")
                : L.T("Applied and verified."));
        }
    }

    public OperationResult Restore(string journalId)
    {
        lock (_gate)
        {
            var journal = store.Load(journalId);
            if (journal is null) return new(false, "", journalId, L.T("Backup not found."));
            if (journal.Status is not (JournalStatus.Applied or JournalStatus.RestoreFailed))
                return new(false, journal.OptimizationId, journalId, L.F("Nothing to restore (status: {0}).", journal.Status));

            var errors = RestoreAll(journal);
            journal.Status = errors.Count == 0 ? JournalStatus.Restored : JournalStatus.RestoreFailed;
            journal.Error = errors.Count == 0 ? null : string.Join("; ", errors);
            store.Save(journal);
            Record(journal, errors.Count == 0 ? HistoryAction.Restored : HistoryAction.RestoreFailed,
                errors.Count == 0 ? L.T("Original values restored and verified.") : journal.Error!);
            return errors.Count == 0
                ? new(true, journal.OptimizationId, journalId, L.T("Original settings restored and verified."))
                : new(false, journal.OptimizationId, journalId, L.F("Restore incomplete: {0}", journal.Error));
        }
    }

    /// <summary>The most recent backup that can still be restored for this optimization.</summary>
    public ChangeJournal? GetRestorableJournal(string optimizationId) =>
        store.LoadAll().Journals
            .Where(j => j.OptimizationId == optimizationId && j.Status is JournalStatus.Applied or JournalStatus.RestoreFailed)
            .OrderByDescending(j => j.CreatedUtc)
            .FirstOrDefault();

    /// <summary>Call at startup. Rolls back every journal left InProgress by a crash or power loss.</summary>
    public IReadOnlyList<OperationResult> RecoverInterrupted()
    {
        lock (_gate)
        {
            var results = new List<OperationResult>();
            foreach (var journal in store.LoadAll().Journals.Where(j => j.Status == JournalStatus.InProgress))
            {
                var errors = RestoreAll(journal);
                journal.Status = errors.Count == 0 ? JournalStatus.RolledBack : JournalStatus.RestoreFailed;
                journal.Error = errors.Count == 0 ? L.T("Interrupted; rolled back at startup.") : string.Join("; ", errors);
                store.Save(journal);
                Record(journal, HistoryAction.RecoveredInterrupted, journal.Error);
                results.Add(new(errors.Count == 0, journal.OptimizationId, journal.Id, journal.Error));
            }
            return results;
        }
    }

    private List<string> RestoreAll(ChangeJournal journal)
    {
        var errors = new List<string>();
        for (var i = journal.Originals.Count - 1; i >= 0; i--)
        {
            var s = journal.Originals[i];
            try { restorer.Restore(s); }
            catch (Exception ex) { errors.Add($"{s.Target}: {ex.Message}"); }
        }
        return errors;
    }

    private void Record(ChangeJournal j, HistoryAction action, string details)
    {
        try { history?.Record(new HistoryEntry(DateTime.UtcNow, j.OptimizationId, j.OptimizationTitle, action, j.Id, details)); }
        catch { /* the journal on disk is the source of truth; history is best-effort */ }
    }
}
