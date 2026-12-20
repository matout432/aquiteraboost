namespace Aquitera.GameBooster.Core.History;

public enum HistoryAction { Applied, ApplyFailedRolledBack, ApplyFailedRollbackIncomplete, Restored, RestoreFailed, RecoveredInterrupted }

public sealed record HistoryEntry(
    DateTime TimestampUtc,
    string OptimizationId,
    string Title,
    HistoryAction Action,
    string? JournalId,
    string Details);

public interface IOptimizationHistory
{
    void Record(HistoryEntry entry);
    IReadOnlyList<HistoryEntry> GetRecent(int count);
}
