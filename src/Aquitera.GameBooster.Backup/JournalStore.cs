using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aquitera.GameBooster.Core.Optimization;

namespace Aquitera.GameBooster.Backup;

public enum JournalStatus
{
    /// <summary>Originals saved, changes being written. Seen at startup = the app was interrupted.</summary>
    InProgress,
    Applied,
    RolledBack,
    Restored,
    /// <summary>Restore did not complete; the journal stays usable for a retry.</summary>
    RestoreFailed,
}

public sealed class ChangeJournal
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string OptimizationId { get; set; } = "";
    public string OptimizationTitle { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public JournalStatus Status { get; set; }
    public List<SettingSnapshot> Originals { get; set; } = [];
    public string? Error { get; set; }
}

public sealed record JournalLoadResult(IReadOnlyList<ChangeJournal> Journals, IReadOnlyList<string> CorruptFiles);

/// <summary>
/// Stores one JSON file per journal, with a SHA-256 checksum over the payload.
/// Writes go to a temp file that is flushed to disk and then atomically renamed,
/// so a crash mid-write leaves either the old or the new journal, never a torn one.
/// </summary>
public sealed class JournalStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private const string Suffix = ".journal.json";

    public string RootPath { get; }

    public JournalStore(string rootPath)
    {
        RootPath = rootPath;
        Directory.CreateDirectory(rootPath);
    }

    public void Save(ChangeJournal journal)
    {
        journal.UpdatedUtc = DateTime.UtcNow;
        var payload = JsonSerializer.Serialize(journal, Json);
        var envelope = JsonSerializer.Serialize(new Envelope { Sha256 = Hash(payload), Payload = payload }, Json);

        var final = PathFor(journal.Id);
        var temp = final + ".tmp";
        using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(Encoding.UTF8.GetBytes(envelope));
            fs.Flush(flushToDisk: true);
        }
        File.Move(temp, final, overwrite: true);
    }

    public ChangeJournal? Load(string id)
    {
        var path = PathFor(id);
        return File.Exists(path) ? Read(path) : null;
    }

    public JournalLoadResult LoadAll()
    {
        var journals = new List<ChangeJournal>();
        var corrupt = new List<string>();
        foreach (var file in Directory.EnumerateFiles(RootPath, "*" + Suffix))
        {
            try { journals.Add(Read(file)); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException) { corrupt.Add(file); }
        }
        return new JournalLoadResult(journals.OrderBy(j => j.CreatedUtc).ToList(), corrupt);
    }

    private static ChangeJournal Read(string path)
    {
        var envelope = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(path, Encoding.UTF8), Json)
                       ?? throw new InvalidDataException("Empty journal");
        if (envelope.Payload is null || !string.Equals(Hash(envelope.Payload), envelope.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException($"Checksum mismatch in {Path.GetFileName(path)}");
        return JsonSerializer.Deserialize<ChangeJournal>(envelope.Payload, Json) ?? throw new InvalidDataException("Empty payload");
    }

    private string PathFor(string id)
    {
        if (id.Length == 0 || id.Any(c => !char.IsAsciiLetterOrDigit(c))) throw new ArgumentException("Invalid journal id", nameof(id));
        return Path.Combine(RootPath, id + Suffix);
    }

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    private sealed class Envelope
    {
        public int Format { get; set; } = 1;
        public string? Sha256 { get; set; }
        public string? Payload { get; set; }
    }
}
