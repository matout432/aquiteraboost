using Aquitera.GameBooster.Core.Localization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Aquitera.GameBooster.Updater;

public sealed record DownloadResult(bool Success, string? FilePath, string Message);

/// <summary>
/// Downloads a release installer and accepts it only if every check passes:
/// HTTPS from github.com, exact size, SHA-256 equal to the digest GitHub published for the asset,
/// and an MSI whose product name, UpgradeCode and version are Aquitera's and the expected release.
/// A file that fails any check is deleted. Nothing is installed here.
/// </summary>
public sealed class UpdateDownloader(HttpClient http, string downloadDirectory)
{
    public async Task<DownloadResult> DownloadAsync(ReleaseInfo release, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (release.Installer is not { } asset) return new(false, null, L.T("This release has no Windows installer attached."));
        if (asset.Sha256 is not { Length: 64 } expected)
            return new(false, null, L.T("GitHub did not publish a SHA-256 for this installer, so the download cannot be verified. Download it from the release page instead."));
        if (!GitHubUpdateChecker.IsGitHub(asset.DownloadUrl)) return new(false, null, L.T("The installer is not hosted on github.com; refused."));

        Directory.CreateDirectory(downloadDirectory);
        var final = Path.Combine(downloadDirectory, asset.Name);
        var partial = final + ".partial";
        TryDelete(partial);

        try
        {
            using (var response = await http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    return new(false, null, L.F("Download failed: GitHub answered {0} {1}.", (int)response.StatusCode, response.ReasonPhrase));
                if (response.RequestMessage?.RequestUri is { } finalUri && finalUri.Scheme != Uri.UriSchemeHttps)
                    return new(false, null, L.T("The download was redirected to a non-HTTPS address; refused."));

                // The file must be closed before a rejected download can be deleted.
                var failure = await CopyAndHashAsync(response, partial, asset, expected, progress, ct).ConfigureAwait(false);
                if (failure is not null) return Reject(partial, failure);
            }

            var check = MsiPackageInspector.Validate(partial, release.Version);
            if (!check.IsValid) return Reject(partial, check.Message);

            TryDelete(final);
            File.Move(partial, final);
            return new(true, final, L.F("Downloaded and verified: SHA-256 matches GitHub's, {0}", check.Message));
        }
        catch (OperationCanceledException)
        {
            TryDelete(partial);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            TryDelete(partial);
            return new(false, null, L.F("Download failed: {0}", ex.Message));
        }
    }

    /// <summary>Streams the body to <paramref name="path"/> while hashing it. Returns a refusal reason, or null if size and SHA-256 match.</summary>
    private static async Task<string?> CopyAndHashAsync(HttpResponseMessage response, string path, UpdateAsset asset, string expected, IProgress<double>? progress, CancellationToken ct)
    {
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (asset.Size > 0 && total > asset.Size) return L.T("The download is larger than the published size; refused.");
            sha.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            if (asset.Size > 0) progress?.Report((double)total / asset.Size);
        }
        if (asset.Size > 0 && total != asset.Size) return L.F("Incomplete download ({0:N0} of {1:N0} bytes).", total, asset.Size);
        var actual = Convert.ToHexString(sha.GetHashAndReset());
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
            ? null
            : L.F("SHA-256 mismatch: the file is not the one GitHub published (expected {0}…, got {1}…).", expected[..12], actual[..12]);
    }

    private static DownloadResult Reject(string path, string message)
    {
        TryDelete(path);
        return new(false, null, message);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed record MsiCheck(bool IsValid, string Message, string? ProductName = null, string? UpgradeCode = null, Version? Version = null);

/// <summary>Reads an MSI's Property table read-only through msi.dll.</summary>
public static class MsiPackageInspector
{
    public static MsiCheck Validate(string path, Version expectedVersion)
    {
        IReadOnlyDictionary<string, string> props;
        try { props = ReadProperties(path, "ProductName", "UpgradeCode", "ProductVersion"); }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return new(false, L.F("Not a valid Windows Installer package: {0}", ex.Message));
        }

        props.TryGetValue("ProductName", out var name);
        props.TryGetValue("UpgradeCode", out var code);
        props.TryGetValue("ProductVersion", out var ver);
        Version.TryParse(ver, out var version);

        if (!string.Equals(name, UpdateSource.ProductName, StringComparison.Ordinal))
            return new(false, L.F("The package is \"{0}\", not {1}; refused.", name, UpdateSource.ProductName), name, code, version);
        if (!string.Equals(code, UpdateSource.UpgradeCode, StringComparison.OrdinalIgnoreCase))
            return new(false, L.T("The package's upgrade code is not Aquitera's; refused."), name, code, version);
        if (version is null || new Version(version.Major, version.Minor, Math.Max(version.Build, 0)) != expectedVersion)
            return new(false, L.F("The package is version {0}, not {1}; refused.", ver, expectedVersion.ToString(3)), name, code, version);
        return new(true, L.F("package is {0} {1}.", name, version.ToString(3)), name, code, version);
    }

    public static IReadOnlyDictionary<string, string> ReadProperties(string path, params string[] names)
    {
        if (!File.Exists(path)) throw new IOException($"File not found: {path}");
        var rc = MsiOpenDatabase(path, IntPtr.Zero /* MSIDBOPEN_READONLY */, out var db);
        if (rc != 0) throw new InvalidDataException($"msi.dll error {rc} opening the package");
        try
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var n in names)
            {
                // Property names are compile-time constants from this class: no SQL built from outside input.
                if (MsiDatabaseOpenView(db, $"SELECT `Value` FROM `Property` WHERE `Property` = '{n}'", out var view) != 0)
                    throw new InvalidDataException("the package has no Property table");
                try
                {
                    if (MsiViewExecute(view, IntPtr.Zero) != 0) continue;
                    if (MsiViewFetch(view, out var record) != 0) continue;
                    try
                    {
                        uint len = 0;
                        var sb = new System.Text.StringBuilder(1);
                        rc = MsiRecordGetString(record, 1, sb, ref len); // ERROR_MORE_DATA → len = needed
                        sb = new System.Text.StringBuilder((int)len + 1);
                        len++;
                        if (MsiRecordGetString(record, 1, sb, ref len) == 0) result[n] = sb.ToString();
                    }
                    finally { MsiCloseHandle(record); }
                }
                finally { MsiCloseHandle(view); }
            }
            return result;
        }
        finally { MsiCloseHandle(db); }
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiOpenDatabaseW")]
    private static extern uint MsiOpenDatabase(string path, IntPtr persist, out IntPtr handle);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiDatabaseOpenViewW")]
    private static extern uint MsiDatabaseOpenView(IntPtr db, string query, out IntPtr view);

    [DllImport("msi.dll")] private static extern uint MsiViewExecute(IntPtr view, IntPtr record);
    [DllImport("msi.dll")] private static extern uint MsiViewFetch(IntPtr view, out IntPtr record);

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiRecordGetStringW")]
    private static extern uint MsiRecordGetString(IntPtr record, uint field, System.Text.StringBuilder value, ref uint length);

    [DllImport("msi.dll")] private static extern uint MsiCloseHandle(IntPtr handle);
}
