using System.Text.Json;
using System.Text.Json.Serialization;
using Aquitera.GameBooster.Games;

namespace Aquitera.GameBooster.Audio;

public enum RecommendationBasis
{
    /// <summary>The game's publisher documents the option and its effect.</summary>
    Publisher,
    /// <summary>Several independent guides agree; not confirmed by the publisher.</summary>
    Community,
}

public sealed record AudioSettingRecommendation(
    string Setting,
    string Value,
    string Why,
    RecommendationBasis Basis,
    bool HeadWornOnly);

public sealed record ProfileSource(string Title, string Url);

public sealed record GameAudioProfile(
    string Id,
    string Name,
    IReadOnlyList<string> LibraryIds,
    IReadOnlyList<string> Executables,
    string? OwnSpatialOption,
    IReadOnlyList<AudioSettingRecommendation> Settings,
    IReadOnlyList<string> Notes,
    IReadOnlyList<ProfileSource> Sources)
{
    public bool HasOwnSpatialOption => !string.IsNullOrWhiteSpace(OwnSpatialOption);
}

public sealed record GameAudioCatalog(
    int SchemaVersion,
    DateOnly Reviewed,
    string Policy,
    IReadOnlyList<AudioSettingRecommendation> General,
    IReadOnlyList<GameAudioProfile> Games)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public const int SupportedSchemaVersion = 1;

    /// <summary>The catalog shipped inside the application.</summary>
    public static GameAudioCatalog LoadEmbedded()
    {
        using var stream = typeof(GameAudioCatalog).Assembly.GetManifestResourceStream("Aquitera.GameAudioProfiles.json")
            ?? throw new InvalidOperationException("Embedded game audio profiles are missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Parses and validates a catalog. Throws <see cref="FormatException"/> on any unusable entry.</summary>
    public static GameAudioCatalog Parse(string json)
    {
        GameAudioCatalog? catalog;
        try { catalog = JsonSerializer.Deserialize<GameAudioCatalog>(json, Options); }
        catch (JsonException ex) { throw new FormatException($"Game audio profiles are not valid JSON: {ex.Message}", ex); }
        if (catalog is null) throw new FormatException("Game audio profiles are empty.");
        if (catalog.SchemaVersion != SupportedSchemaVersion)
            throw new FormatException($"Unsupported game audio profile schema {catalog.SchemaVersion} (expected {SupportedSchemaVersion}).");

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in catalog.Games ?? [])
        {
            if (string.IsNullOrWhiteSpace(g.Id) || !ids.Add(g.Id)) throw new FormatException($"Missing or duplicate game id '{g.Id}'.");
            if (string.IsNullOrWhiteSpace(g.Name)) throw new FormatException($"Game '{g.Id}' has no name.");
            if ((g.Executables?.Count ?? 0) == 0 && (g.LibraryIds?.Count ?? 0) == 0)
                throw new FormatException($"Game '{g.Id}' cannot be detected: no executable and no library id.");
            if ((g.Settings?.Count ?? 0) == 0) throw new FormatException($"Game '{g.Id}' has no settings.");
            if ((g.Sources?.Count ?? 0) == 0) throw new FormatException($"Game '{g.Id}' has no source: unsourced recommendations are not allowed.");
            foreach (var s in g.Sources!)
                if (!Uri.TryCreate(s.Url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
                    throw new FormatException($"Game '{g.Id}' has a source that is not an https URL: {s.Url}");
            foreach (var s in g.Settings!) Validate(s, g.Id);
        }
        foreach (var s in catalog.General ?? []) Validate(s, "general");
        return catalog with { General = catalog.General ?? [], Games = catalog.Games ?? [] };
    }

    private static void Validate(AudioSettingRecommendation s, string owner)
    {
        if (string.IsNullOrWhiteSpace(s.Setting) || string.IsNullOrWhiteSpace(s.Value) || string.IsNullOrWhiteSpace(s.Why))
            throw new FormatException($"A setting of '{owner}' is missing its name, value or reason.");
    }
}

public enum GameAudioPresence { NotDetected, Installed, Running }

public sealed record GameAudioMatch(GameAudioProfile Profile, GameAudioPresence Presence, string? Platform);

public static class GameAudioMatcher
{
    /// <summary>
    /// Matches profiles against the scanned library (by launcher id) and the running process names
    /// (file names such as "cod.exe", compared case-insensitively). Running wins over installed.
    /// </summary>
    public static IReadOnlyList<GameAudioMatch> Match(
        IEnumerable<GameAudioProfile> profiles, IEnumerable<GameInstall> library, IEnumerable<string> runningExecutables)
    {
        var installed = library.GroupBy(g => g.UniqueId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var running = new HashSet<string>(runningExecutables.Select(Path.GetFileName).OfType<string>(), StringComparer.OrdinalIgnoreCase);

        return profiles.Select(p =>
        {
            if (p.Executables.Any(running.Contains)) return new GameAudioMatch(p, GameAudioPresence.Running, null);
            var install = p.LibraryIds.Select(id => installed.GetValueOrDefault(id)).FirstOrDefault(i => i is not null);
            return install is not null
                ? new GameAudioMatch(p, GameAudioPresence.Installed, install.Platform)
                : new GameAudioMatch(p, GameAudioPresence.NotDetected, null);
        })
        .OrderByDescending(m => m.Presence)
        .ThenBy(m => m.Profile.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToList();
    }

    /// <summary>File names of running processes, e.g. "cod.exe". Processes that exit meanwhile are skipped.</summary>
    public static IReadOnlyList<string> RunningExecutables()
    {
        var names = new List<string>();
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            using (p)
            {
                try { names.Add(p.ProcessName + ".exe"); }
                catch (InvalidOperationException) { /* exited */ }
            }
        }
        return names;
    }
}
