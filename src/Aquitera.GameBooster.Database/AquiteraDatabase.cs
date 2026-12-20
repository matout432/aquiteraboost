using System.Globalization;
using Aquitera.GameBooster.Core.History;
using Microsoft.Data.Sqlite;

namespace Aquitera.GameBooster.Database;

/// <summary>SQLite storage with forward-only, transactional, versioned migrations.</summary>
public sealed class AquiteraDatabase
{
    private static readonly (int Version, string Sql)[] Migrations =
    [
        (1, """
            CREATE TABLE Hardware (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CollectedUtc TEXT NOT NULL,
                SnapshotJson TEXT NOT NULL);
            CREATE TABLE Games (
                UniqueId TEXT PRIMARY KEY,
                Platform TEXT NOT NULL,
                Name TEXT NOT NULL,
                InstallPath TEXT NOT NULL,
                Executable TEXT,
                SizeBytes INTEGER,
                LastSeenUtc TEXT NOT NULL);
            CREATE TABLE GameProfiles (
                Id TEXT PRIMARY KEY,
                GameUniqueId TEXT,
                Name TEXT NOT NULL,
                ProfileJson TEXT NOT NULL,
                Source TEXT NOT NULL,
                Version INTEGER NOT NULL DEFAULT 1);
            CREATE TABLE Optimizations (
                Id TEXT PRIMARY KEY,
                Title TEXT NOT NULL,
                Category TEXT NOT NULL,
                Risk TEXT NOT NULL,
                Enabled INTEGER NOT NULL DEFAULT 1);
            CREATE TABLE OptimizationHistory (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                TimestampUtc TEXT NOT NULL,
                OptimizationId TEXT NOT NULL,
                Title TEXT NOT NULL,
                Action TEXT NOT NULL,
                JournalId TEXT,
                Details TEXT NOT NULL);
            CREATE INDEX IX_OptimizationHistory_Time ON OptimizationHistory (TimestampUtc DESC);
            CREATE TABLE Benchmarks (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Category TEXT NOT NULL,
                StartedUtc TEXT NOT NULL,
                DurationMs INTEGER NOT NULL,
                HardwareId INTEGER REFERENCES Hardware(Id),
                DriverVersions TEXT,
                ParametersJson TEXT,
                TemperatureC REAL,
                ResultJson TEXT NOT NULL);
            CREATE TABLE GamingSessions (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                GameUniqueId TEXT NOT NULL,
                StartedUtc TEXT NOT NULL,
                EndedUtc TEXT,
                ProfileId TEXT,
                SummaryJson TEXT);
            CREATE TABLE MonitoringSamples (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                SessionId INTEGER REFERENCES GamingSessions(Id) ON DELETE CASCADE,
                TimestampUtc TEXT NOT NULL,
                CpuPercent REAL,
                GpuPercent REAL,
                MemoryUsedBytes INTEGER,
                FrameTimeMs REAL);
            CREATE INDEX IX_MonitoringSamples_Session ON MonitoringSamples (SessionId, TimestampUtc);
            CREATE TABLE Drivers (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                DeviceName TEXT NOT NULL,
                Vendor TEXT,
                Version TEXT,
                DriverDate TEXT,
                SeenUtc TEXT NOT NULL);
            CREATE TABLE UserSettings (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL);
            CREATE TABLE Backups (
                JournalId TEXT PRIMARY KEY,
                OptimizationId TEXT NOT NULL,
                CreatedUtc TEXT NOT NULL,
                Status TEXT NOT NULL);
            CREATE TABLE Diagnostics (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                TimestampUtc TEXT NOT NULL,
                Kind TEXT NOT NULL,
                Severity TEXT NOT NULL,
                Message TEXT NOT NULL,
                DataJson TEXT);
            """),
        (2, """
            ALTER TABLE GamingSessions ADD COLUMN GameName TEXT NOT NULL DEFAULT '';
            ALTER TABLE GamingSessions ADD COLUMN Status TEXT NOT NULL DEFAULT 'Recording';
            ALTER TABLE GamingSessions ADD COLUMN ConditionsJson TEXT;
            ALTER TABLE GamingSessions ADD COLUMN ActiveOptimizationsJson TEXT NOT NULL DEFAULT '[]';
            ALTER TABLE MonitoringSamples ADD COLUMN VramUsedBytes INTEGER;
            ALTER TABLE MonitoringSamples ADD COLUMN Fps REAL;
            CREATE INDEX IX_GamingSessions_Game ON GamingSessions (GameUniqueId, StartedUtc);
            """),
    ];

    public static int LatestVersion => Migrations[^1].Version;

    public string ConnectionString { get; }

    public AquiteraDatabase(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        ConnectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(ConnectionString);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=3000;";
        cmd.ExecuteNonQuery();
        return c;
    }

    /// <summary>
    /// Applies pending migrations up to <paramref name="targetVersion"/> (default: latest), each in its
    /// own transaction. Returns the resulting version.
    /// </summary>
    public int Migrate(int? targetVersion = null)
    {
        using var c = Open();
        Exec(c, null, "CREATE TABLE IF NOT EXISTS SchemaVersion (Version INTEGER PRIMARY KEY, AppliedUtc TEXT NOT NULL);");
        var current = GetSchemaVersion(c);
        var target = targetVersion ?? LatestVersion;
        foreach (var (version, sql) in Migrations.Where(m => m.Version > current && m.Version <= target))
        {
            using var tx = c.BeginTransaction();
            Exec(c, tx, sql);
            using var ins = c.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO SchemaVersion (Version, AppliedUtc) VALUES ($v, $t)";
            ins.Parameters.AddWithValue("$v", version);
            ins.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            ins.ExecuteNonQuery();
            tx.Commit();
            current = version;
        }
        return current;
    }

    public int GetSchemaVersion()
    {
        using var c = Open();
        return GetSchemaVersion(c);
    }

    public IReadOnlyList<string> GetTableNames()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    private static int GetSchemaVersion(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='SchemaVersion'";
        if (cmd.ExecuteScalar() is null) return 0;
        cmd.CommandText = "SELECT COALESCE(MAX(Version), 0) FROM SchemaVersion";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void Exec(SqliteConnection c, SqliteTransaction? tx, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}

public sealed class HistoryRepository(AquiteraDatabase db) : IOptimizationHistory
{
    public void Record(HistoryEntry e)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO OptimizationHistory (TimestampUtc, OptimizationId, Title, Action, JournalId, Details)
            VALUES ($t, $id, $title, $action, $journal, $details)
            """;
        cmd.Parameters.AddWithValue("$t", e.TimestampUtc.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$id", e.OptimizationId);
        cmd.Parameters.AddWithValue("$title", e.Title);
        cmd.Parameters.AddWithValue("$action", e.Action.ToString());
        cmd.Parameters.AddWithValue("$journal", (object?)e.JournalId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$details", e.Details);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<HistoryEntry> GetRecent(int count)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT TimestampUtc, OptimizationId, Title, Action, JournalId, Details FROM OptimizationHistory ORDER BY Id DESC LIMIT $n";
        cmd.Parameters.AddWithValue("$n", count);
        using var r = cmd.ExecuteReader();
        var list = new List<HistoryEntry>();
        while (r.Read())
        {
            list.Add(new HistoryEntry(
                DateTime.Parse(r.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                r.GetString(1),
                r.GetString(2),
                Enum.TryParse<HistoryAction>(r.GetString(3), out var a) ? a : HistoryAction.Applied,
                r.IsDBNull(4) ? null : r.GetString(4),
                r.GetString(5)));
        }
        return list;
    }
}

public sealed class SettingsRepository(AquiteraDatabase db)
{
    public string? Get(string key)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Value FROM UserSettings WHERE Key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    public void Set(string key, string value)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO UserSettings (Key, Value) VALUES ($k, $v) ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }
}
