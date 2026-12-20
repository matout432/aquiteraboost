using Aquitera.GameBooster.Core.Localization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aquitera.GameBooster.Updater;

/// <summary>Where releases are published. Only this repository is ever queried.</summary>
public static class UpdateSource
{
    public const string Repository = "matout432/aquiteraboost";
    public const string LatestReleaseApi = "https://api.github.com/repos/" + Repository + "/releases/latest";
    public const string ReleasesPage = "https://github.com/" + Repository + "/releases";

    /// <summary>Must equal the UpgradeCode in installer/Package.wxs (checked by a test).</summary>
    public const string UpgradeCode = "{60477342-401D-463B-AA5B-7E54B2EC755A}";

    public const string ProductName = "Aquitera Game Booster Ultimate";
}

public sealed record UpdateAsset(string Name, Uri DownloadUrl, long Size, string? Sha256);

public sealed record ReleaseInfo(
    Version Version,
    string Tag,
    string Name,
    string Notes,
    Uri PageUrl,
    DateTimeOffset? PublishedAt,
    UpdateAsset? Installer)
{
    /// <summary>A download can be verified only when GitHub published the installer's SHA-256.</summary>
    public bool CanVerifyDownload => Installer?.Sha256 is { Length: 64 };
}

public enum UpdateStatus { UpToDate, Available, Failed }

public sealed record UpdateCheckResult(UpdateStatus Status, ReleaseInfo? Release, string Message)
{
    public static UpdateCheckResult Fail(string message) => new(UpdateStatus.Failed, null, message);
}

/// <summary>
/// Asks GitHub for the latest published release (drafts and pre-releases are excluded by GitHub's
/// /releases/latest) and compares it with the running version. One anonymous HTTPS request: no account,
/// no identifier, nothing about the PC is sent beyond what any HTTPS request carries (IP address, a generic User-Agent).
/// </summary>
public sealed partial class GitHubUpdateChecker(HttpClient http)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static HttpClient CreateHttpClient(Version appVersion)
    {
        var client = new HttpClient { Timeout = Timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AquiteraGameBooster", appVersion.ToString(3)));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    public async Task<UpdateCheckResult> CheckAsync(Version current, CancellationToken ct = default)
    {
        string json;
        try
        {
            using var response = await http.GetAsync(UpdateSource.LatestReleaseApi, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return UpdateCheckResult.Fail(L.T("No release has been published yet."));
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                return UpdateCheckResult.Fail("GitHub limits anonymous update checks to 60 per hour; try again later.");
            if (!response.IsSuccessStatusCode)
                return UpdateCheckResult.Fail(L.F("GitHub answered {0} {1}.", (int)response.StatusCode, response.ReasonPhrase));
            json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return UpdateCheckResult.Fail(L.T("GitHub did not answer within 10 seconds."));
        }
        catch (HttpRequestException ex)
        {
            return UpdateCheckResult.Fail(L.F("Could not reach GitHub ({0}).", ex.Message));
        }

        ReleaseInfo release;
        try { release = ParseRelease(json); }
        catch (FormatException ex) { return UpdateCheckResult.Fail(ex.Message); }

        return Compare(current, release);
    }

    public static UpdateCheckResult Compare(Version current, ReleaseInfo release)
    {
        var cur = Normalize(current);
        return release.Version > cur
            ? new UpdateCheckResult(UpdateStatus.Available, release, L.F("Version {0} is available (you have {1}).", release.Version.ToString(3), cur.ToString(3)))
            : new UpdateCheckResult(UpdateStatus.UpToDate, release, L.F("Up to date ({0}; latest release {1}).", cur.ToString(3), release.Version.ToString(3)));
    }

    /// <summary>Parses a GitHub release object. Throws <see cref="FormatException"/> when it is not a usable release.</summary>
    public static ReleaseInfo ParseRelease(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException ex) { throw new FormatException($"GitHub's answer is not valid JSON: {ex.Message}", ex); }
        using (doc)
        {
            var r = doc.RootElement;
            string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            if (r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) throw new FormatException("The latest release is a draft.");
            if (r.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) throw new FormatException("The latest release is a pre-release.");

            var tag = Str(r, "tag_name") ?? throw new FormatException("The release has no tag.");
            var version = ParseTag(tag) ?? throw new FormatException($"Release tag \"{tag}\" is not a version (expected v1.2.3).");
            var page = Str(r, "html_url") is { } h && Uri.TryCreate(h, UriKind.Absolute, out var hu) && IsGitHub(hu)
                ? hu : new Uri(UpdateSource.ReleasesPage);
            DateTimeOffset? published = DateTimeOffset.TryParse(Str(r, "published_at"), out var pub) ? pub : null;

            UpdateAsset? installer = null;
            var expectedName = InstallerFileName(version);
            if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    if (!string.Equals(Str(a, "name"), expectedName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (Str(a, "state") is { } state && state != "uploaded") continue;
                    if (Str(a, "browser_download_url") is not { } url || !Uri.TryCreate(url, UriKind.Absolute, out var u) || !IsGitHub(u)) continue;
                    var size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var l) ? l : 0;
                    var digest = Str(a, "digest");
                    var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && Sha256Hex().IsMatch(digest[7..])
                        ? digest[7..].ToUpperInvariant() : null;
                    installer = new UpdateAsset(expectedName, u, size, sha);
                    break;
                }
            }
            return new ReleaseInfo(version, tag, Str(r, "name") ?? tag, Str(r, "body") ?? "", page, published, installer);
        }
    }

    /// <summary>"v0.3.0" or "0.3.0" → 0.3.0. Pre-release suffixes ("-beta") are not versions here.</summary>
    public static Version? ParseTag(string tag)
    {
        var t = tag.Trim();
        if (t.StartsWith('v') || t.StartsWith('V')) t = t[1..];
        return TagVersion().IsMatch(t) && Version.TryParse(t, out var v) ? Normalize(v) : null;
    }

    /// <summary>Installer name produced by build-installer.ps1.</summary>
    public static string InstallerFileName(Version v) => $"AquiteraGameBoosterUltimate-{v.ToString(3)}-x64.msi";

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    /// <summary>Downloads are accepted only from GitHub's own hosts over HTTPS.</summary>
    internal static bool IsGitHub(Uri u) => u.Scheme == Uri.UriSchemeHttps && u.Host is "github.com" or "api.github.com";

    [GeneratedRegex(@"^\d+\.\d+(\.\d+)?$")] private static partial Regex TagVersion();
    [GeneratedRegex("^[0-9a-fA-F]{64}$")] private static partial Regex Sha256Hex();
}
