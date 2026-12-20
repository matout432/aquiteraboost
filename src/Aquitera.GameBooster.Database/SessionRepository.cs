using System.Globalization;
using System.Text.Json;
using Aquitera.GameBooster.Core.Sessions;
using Microsoft.Data.Sqlite;

namespace Aquitera.GameBooster.Database;

public sealed class SessionRepository(AquiteraDatabase db)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public long Create(string gameUniqueId, string gameName, DateTime startedUtc, SessionConditions conditions, IReadOnlyList<string> activeOptimizations)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO GamingSessions (GameUniqueId, GameName, StartedUtc, Status, ConditionsJson, ActiveOptimizationsJson)
            VALUES ($game, $name, $start, $status, $cond, $opts);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$game", gameUniqueId);
        cmd.Parameters.AddWithValue("$name", gameName);
        cmd.Parameters.AddWithValue("$start", Iso(startedUtc));
        cmd.Parameters.AddWithValue("$status", SessionStatus.Recording);
        cmd.Parameters.AddWithValue("$cond", JsonSerializer.Serialize(conditions, Json));
        cmd.Parameters.AddWithValue("$opts", JsonSerializer.Serialize(activeOptimizations, Json));
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public void AddSamples(long sessionId, IReadOnlyList<SessionSample> samples)
    {
        if (samples.Count == 0) return;
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO MonitoringSamples (SessionId, TimestampUtc, CpuPercent, GpuPercent, MemoryUsedBytes, VramUsedBytes, FrameTimeMs, Fps)
            VALUES ($s, $t, $cpu, $gpu, $mem, $vram, $ft, $fps)
            """;
        var p = new[] { "$s", "$t", "$cpu", "$gpu", "$mem", "$vram", "$ft", "$fps" }
            .Select(n => cmd.Parameters.Add(new SqliteParameter { ParameterName = n })).ToArray();
        foreach (var s in samples)
        {
            p[0].Value = sessionId;
            p[1].Value = Iso(s.TimestampUtc);
            p[2].Value = (object?)s.CpuPercent ?? DBNull.Value;
            p[3].Value = (object?)s.GpuPercent ?? DBNull.Value;
            p[4].Value = s.MemoryUsedBytes;
            p[5].Value = (object?)s.VramUsedBytes ?? DBNull.Value;
            p[6].Value = (object?)s.FrameTimeMs ?? DBNull.Value;
            p[7].Value = (object?)s.Fps ?? DBNull.Value;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void Complete(long sessionId, DateTime endedUtc, string status, SessionSummary summary)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE GamingSessions SET EndedUtc = $end, Status = $status, SummaryJson = $sum WHERE Id = $id";
        cmd.Parameters.AddWithValue("$end", Iso(endedUtc));
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$sum", JsonSerializer.Serialize(summary, Json));
        cmd.Parameters.AddWithValue("$id", sessionId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Marks sessions left "Recording" by a crash as Interrupted. Returns how many were closed.</summary>
    public int CloseAbandoned()
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            UPDATE GamingSessions
            SET Status = $interrupted,
                EndedUtc = COALESCE((SELECT MAX(TimestampUtc) FROM MonitoringSamples m WHERE m.SessionId = GamingSessions.Id), StartedUtc)
            WHERE Status = $recording
            """;
        cmd.Parameters.AddWithValue("$interrupted", SessionStatus.Interrupted);
        cmd.Parameters.AddWithValue("$recording", SessionStatus.Recording);
        return cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<GamingSession> GetRecent(int count)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"{SelectSessions} ORDER BY StartedUtc DESC LIMIT $n";
        cmd.Parameters.AddWithValue("$n", count);
        return ReadSessions(cmd);
    }

    public GamingSession? Get(long id)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"{SelectSessions} WHERE Id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        return ReadSessions(cmd).FirstOrDefault();
    }

    public IReadOnlyList<SessionSample> GetSamples(long sessionId)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT TimestampUtc, CpuPercent, GpuPercent, MemoryUsedBytes, VramUsedBytes, FrameTimeMs, Fps
            FROM MonitoringSamples WHERE SessionId = $id ORDER BY TimestampUtc
            """;
        cmd.Parameters.AddWithValue("$id", sessionId);
        using var r = cmd.ExecuteReader();
        var list = new List<SessionSample>();
        while (r.Read())
        {
            list.Add(new SessionSample(
                ParseIso(r.GetString(0)),
                r.IsDBNull(1) ? null : r.GetDouble(1),
                r.IsDBNull(2) ? null : r.GetDouble(2),
                r.IsDBNull(3) ? 0 : r.GetInt64(3),
                r.IsDBNull(4) ? null : r.GetInt64(4),
                r.IsDBNull(5) ? null : r.GetDouble(5),
                r.IsDBNull(6) ? null : r.GetDouble(6)));
        }
        return list;
    }

    /// <summary>Deletes a session and (by cascade) its samples.</summary>
    public void Delete(long sessionId)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM GamingSessions WHERE Id = $id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        cmd.ExecuteNonQuery();
    }

    private const string SelectSessions =
        "SELECT Id, GameUniqueId, GameName, StartedUtc, EndedUtc, Status, ConditionsJson, ActiveOptimizationsJson, SummaryJson FROM GamingSessions";

    private static List<GamingSession> ReadSessions(SqliteCommand cmd)
    {
        using var r = cmd.ExecuteReader();
        var list = new List<GamingSession>();
        while (r.Read())
        {
            list.Add(new GamingSession(
                r.GetInt64(0),
                r.GetString(1),
                r.GetString(2),
                ParseIso(r.GetString(3)),
                r.IsDBNull(4) ? null : ParseIso(r.GetString(4)),
                r.GetString(5),
                r.IsDBNull(6) ? null : JsonSerializer.Deserialize<SessionConditions>(r.GetString(6), Json),
                JsonSerializer.Deserialize<List<string>>(r.GetString(7), Json) ?? [],
                r.IsDBNull(8) ? null : JsonSerializer.Deserialize<SessionSummary>(r.GetString(8), Json)));
        }
        return list;
    }

    private static string Iso(DateTime utc) => utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static DateTime ParseIso(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
