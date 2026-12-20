using Aquitera.GameBooster.Core.Localization;
using System.Globalization;
using System.Text.Json;
using Microsoft.Win32;

namespace Aquitera.GameBooster.Games;

public sealed record GameInstall(
    string Platform,
    string PlatformId,
    string Name,
    string InstallPath,
    string? Executable,
    long? SizeBytes)
{
    /// <summary>Stable identifier across scans, e.g. "steam:730".</summary>
    public string UniqueId => $"{Platform.ToLowerInvariant()}:{PlatformId}";

    public char? DriveLetter => InstallPath.Length >= 2 && InstallPath[1] == ':' ? char.ToUpperInvariant(InstallPath[0]) : null;
}

public sealed record ScanResult(IReadOnlyList<GameInstall> Games, IReadOnlyList<string> Warnings);

public interface IGameLibraryScanner
{
    string Platform { get; }
    ScanResult Scan();
}

public sealed class SteamLibraryScanner : IGameLibraryScanner
{
    // Tools that Steam installs as "apps" but are not games.
    private static readonly HashSet<string> NonGameAppIds = ["228980", "1070560", "1391110", "1628350", "1493710"];

    private readonly string? _steamRootOverride;

    /// <param name="steamRoot">Steam install folder; null = read from the registry.</param>
    public SteamLibraryScanner(string? steamRoot = null) => _steamRootOverride = steamRoot;

    public string Platform => "Steam";

    public ScanResult Scan()
    {
        var warnings = new List<string>();
        var root = _steamRootOverride ?? FindSteamRoot();
        if (root is null || !Directory.Exists(root))
            return new ScanResult([], [L.T("Steam is not installed (no SteamPath in the registry).")]);

        var libraries = new List<string> { root };
        var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            try { libraries.AddRange(ParseLibraryFolders(File.ReadAllText(vdf))); }
            catch (FormatException ex) { warnings.Add(L.F("Could not parse {0}: {1}", vdf, ex.Message)); }
        }

        var games = new List<GameInstall>();
        var seen = new HashSet<string>();
        foreach (var lib in libraries.Select(NormalizePath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var steamapps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(steamapps)) { warnings.Add(L.F("Library folder not found: {0}", lib)); continue; }
            foreach (var manifest in Directory.EnumerateFiles(steamapps, "appmanifest_*.acf"))
            {
                try
                {
                    var game = ParseAppManifest(File.ReadAllText(manifest), steamapps);
                    if (game is not null && seen.Add(game.PlatformId)) games.Add(game);
                }
                catch (Exception ex) when (ex is FormatException or IOException)
                {
                    warnings.Add($"Skipped {Path.GetFileName(manifest)}: {ex.Message}");
                }
            }
        }
        return new ScanResult(games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), warnings);
    }

    public static IReadOnlyList<string> ParseLibraryFolders(string text)
    {
        var doc = VdfParser.Parse(text);
        var node = doc.GetObject("libraryfolders") ?? doc.GetObject("LibraryFolders");
        if (node is null) return [];
        var paths = new List<string>();
        foreach (var (key, value) in node.Values)
        {
            if (!int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) continue;
            switch (value)
            {
                case VdfObject o when o.GetString("path") is { Length: > 0 } p: paths.Add(p); break; // current format
                case string s when s.Length > 0: paths.Add(s); break;                                 // pre-2021 format
            }
        }
        return paths;
    }

    public static GameInstall? ParseAppManifest(string text, string steamappsFolder)
    {
        var state = VdfParser.Parse(text).GetObject("AppState") ?? throw new FormatException("No AppState section");
        var appId = state.GetString("appid") ?? throw new FormatException("No appid");
        if (NonGameAppIds.Contains(appId)) return null;
        var installDir = state.GetString("installdir");
        if (string.IsNullOrWhiteSpace(installDir)) return null;

        var path = Path.Combine(steamappsFolder, "common", installDir);
        long? size = long.TryParse(state.GetString("SizeOnDisk"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : null;
        return new GameInstall("Steam", appId, state.GetString("name") ?? installDir, path, null, size);
    }

    private static string? FindSteamRoot()
    {
        using var hkcu = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        if (hkcu?.GetValue("SteamPath") is string p && p.Length > 0) return NormalizePath(p);
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\Valve\Steam");
        return hklm?.GetValue("InstallPath") as string;
    }

    private static string NormalizePath(string p) => Path.GetFullPath(p.Replace('/', '\\')).TrimEnd('\\');
}

public sealed class EpicLibraryScanner : IGameLibraryScanner
{
    private readonly string _manifestDir;

    public EpicLibraryScanner(string? manifestDir = null) =>
        _manifestDir = manifestDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");

    public string Platform => "Epic Games";

    public ScanResult Scan()
    {
        if (!Directory.Exists(_manifestDir))
            return new ScanResult([], [L.T("Epic Games Launcher is not installed (no manifest folder).")]);

        var games = new List<GameInstall>();
        var warnings = new List<string>();
        foreach (var file in Directory.EnumerateFiles(_manifestDir, "*.item"))
        {
            try
            {
                var game = ParseManifest(File.ReadAllText(file));
                if (game is not null) games.Add(game);
            }
            catch (Exception ex) when (ex is JsonException or IOException or KeyNotFoundException)
            {
                warnings.Add($"Skipped {Path.GetFileName(file)}: {ex.Message}");
            }
        }
        return new ScanResult(games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList(), warnings);
    }

    public static GameInstall? ParseManifest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        string? Get(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        if (r.TryGetProperty("bIsIncompleteInstall", out var inc) && inc.ValueKind == JsonValueKind.True) return null;
        var location = Get("InstallLocation");
        var appName = Get("AppName");
        if (string.IsNullOrEmpty(location) || string.IsNullOrEmpty(appName)) return null;

        long? size = r.TryGetProperty("InstallSize", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var l) ? l : null;
        var exe = Get("LaunchExecutable");
        return new GameInstall("Epic Games", appName, Get("DisplayName") ?? appName, location,
            string.IsNullOrEmpty(exe) ? null : Path.Combine(location, exe), size);
    }
}

public sealed class GameLibraryService(IEnumerable<IGameLibraryScanner> scanners)
{
    public static GameLibraryService CreateDefault() => new([new SteamLibraryScanner(), new EpicLibraryScanner()]);

    public ScanResult ScanAll()
    {
        var games = new List<GameInstall>();
        var warnings = new List<string>();
        foreach (var scanner in scanners)
        {
            try
            {
                var r = scanner.Scan();
                games.AddRange(r.Games);
                warnings.AddRange(r.Warnings);
            }
            catch (Exception ex)
            {
                warnings.Add(L.F("{0}: scan failed ({1})", scanner.Platform, ex.Message));
            }
        }
        return new ScanResult(games, warnings);
    }
}
