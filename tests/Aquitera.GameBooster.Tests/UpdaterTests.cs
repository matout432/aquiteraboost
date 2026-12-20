using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Aquitera.GameBooster.Updater;
using Xunit.Abstractions;

namespace Aquitera.GameBooster.Tests;

public sealed class UpdaterTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("aquitera-update-test-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static string Fixture => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "github-release-latest-v0.2.0.json"));

    // ---------- Release parsing (real GitHub answer for v0.2.0) ----------

    [Fact]
    public void Parses_the_real_v020_release()
    {
        var r = GitHubUpdateChecker.ParseRelease(Fixture);
        Assert.Equal(new Version(0, 2, 0), r.Version);
        Assert.Equal("v0.2.0", r.Tag);
        Assert.Equal("https://github.com/matout432/aquiteraboost/releases/tag/v0.2.0", r.PageUrl.AbsoluteUri);
        Assert.NotNull(r.Installer);
        Assert.Equal("AquiteraGameBoosterUltimate-0.2.0-x64.msi", r.Installer!.Name);
        Assert.Equal(51_966_841, r.Installer.Size);
        Assert.Equal("798AF5CA038133E8CA4B5B80688F705367F1CA66A214C52B068F4E99A140AB98", r.Installer.Sha256);
        Assert.True(r.CanVerifyDownload);
        Assert.Equal("github.com", r.Installer.DownloadUrl.Host);
    }

    [Theory]
    [InlineData("0.3.0", UpdateStatus.UpToDate)]
    [InlineData("0.2.0", UpdateStatus.UpToDate)]
    [InlineData("0.2.0.0", UpdateStatus.UpToDate)]
    [InlineData("0.1.9", UpdateStatus.Available)]
    [InlineData("0.1.0", UpdateStatus.Available)]
    public void Compares_versions(string current, UpdateStatus expected)
    {
        var r = GitHubUpdateChecker.ParseRelease(Fixture);
        Assert.Equal(expected, GitHubUpdateChecker.Compare(Version.Parse(current), r).Status);
    }

    [Theory]
    [InlineData("v0.3.0", "0.3.0")]
    [InlineData("0.3.0", "0.3.0")]
    [InlineData("V1.10.2", "1.10.2")]
    [InlineData("v1.2", "1.2.0")]
    [InlineData("v0.3.0-beta", null)]
    [InlineData("latest", null)]
    [InlineData("v1.2.3.4", null)]
    public void Parses_tags(string tag, string? expected)
    {
        var v = GitHubUpdateChecker.ParseTag(tag);
        Assert.Equal(expected, v?.ToString(3));
    }

    [Fact]
    public void Refuses_drafts_prereleases_and_bad_tags()
    {
        Assert.Throws<FormatException>(() => GitHubUpdateChecker.ParseRelease("""{"tag_name":"v9.0.0","draft":true}"""));
        Assert.Throws<FormatException>(() => GitHubUpdateChecker.ParseRelease("""{"tag_name":"v9.0.0","prerelease":true}"""));
        Assert.Throws<FormatException>(() => GitHubUpdateChecker.ParseRelease("""{"tag_name":"nightly"}"""));
        Assert.Throws<FormatException>(() => GitHubUpdateChecker.ParseRelease("""{"name":"no tag"}"""));
        Assert.Throws<FormatException>(() => GitHubUpdateChecker.ParseRelease("<html>rate limited</html>"));
    }

    [Fact]
    public void Ignores_assets_that_are_not_the_expected_installer_on_github()
    {
        const string digest = "sha256:798af5ca038133e8ca4b5b80688f705367f1ca66a214c52b068f4e99a140ab98";
        var json = $$"""
        {"tag_name":"v9.1.0","assets":[
          {"name":"AquiteraGameBoosterUltimate-9.1.0-x64.msi","state":"uploaded","size":10,"digest":"{{digest}}",
           "browser_download_url":"https://evil.example.com/AquiteraGameBoosterUltimate-9.1.0-x64.msi"},
          {"name":"AquiteraGameBoosterUltimate-9.0.0-x64.msi","state":"uploaded","size":10,"digest":"{{digest}}",
           "browser_download_url":"https://github.com/matout432/aquiteraboost/releases/download/v9.1.0/AquiteraGameBoosterUltimate-9.0.0-x64.msi"},
          {"name":"AquiteraGameBoosterUltimate-9.1.0-x64.msi","state":"uploaded","size":10,"digest":"{{digest}}",
           "browser_download_url":"http://github.com/matout432/aquiteraboost/releases/download/v9.1.0/AquiteraGameBoosterUltimate-9.1.0-x64.msi"},
          {"name":"AquiteraGameBoosterUltimate-9.1.0-x64.msi","state":"starter","size":10,"digest":"{{digest}}",
           "browser_download_url":"https://github.com/matout432/aquiteraboost/releases/download/v9.1.0/AquiteraGameBoosterUltimate-9.1.0-x64.msi"}
        ]}
        """;
        var r = GitHubUpdateChecker.ParseRelease(json);
        Assert.Null(r.Installer); // wrong host, wrong version in the name, plain http, upload not finished
        Assert.False(r.CanVerifyDownload);
    }

    [Fact]
    public void Installer_without_a_published_digest_cannot_be_verified()
    {
        var json = """
        {"tag_name":"v9.1.0","assets":[{"name":"AquiteraGameBoosterUltimate-9.1.0-x64.msi","state":"uploaded","size":10,"digest":null,
          "browser_download_url":"https://github.com/matout432/aquiteraboost/releases/download/v9.1.0/AquiteraGameBoosterUltimate-9.1.0-x64.msi"}]}
        """;
        var r = GitHubUpdateChecker.ParseRelease(json);
        Assert.NotNull(r.Installer);
        Assert.Null(r.Installer!.Sha256);
        Assert.False(r.CanVerifyDownload);
    }

    // ---------- HTTP behaviour (fake handler) ----------

    [Fact]
    public async Task Http_failures_become_readable_messages()
    {
        async Task<UpdateCheckResult> Run(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            using var http = new HttpClient(new FakeHandler(respond));
            return await new GitHubUpdateChecker(http).CheckAsync(new Version(0, 3, 0));
        }

        var notFound = await Run(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.Equal(UpdateStatus.Failed, notFound.Status);
        Assert.Contains("No release", notFound.Message);

        var limited = await Run(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        Assert.Contains("60 per hour", limited.Message);

        var offline = await Run(_ => throw new HttpRequestException("No such host is known."));
        Assert.Equal(UpdateStatus.Failed, offline.Status);
        Assert.Contains("Could not reach GitHub", offline.Message);

        var garbage = await Run(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not json") });
        Assert.Equal(UpdateStatus.Failed, garbage.Status);

        string? askedUrl = null;
        var ok = await Run(req => { askedUrl = req.RequestUri!.AbsoluteUri; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixture) }; });
        Assert.Equal(UpdateStatus.UpToDate, ok.Status);
        Assert.Equal(UpdateSource.LatestReleaseApi, askedUrl);
    }

    // ---------- Download verification ----------

    [Fact]
    public async Task Verified_download_of_an_Aquitera_package_succeeds()
    {
        var bytes = CreateMsi(UpdateSource.ProductName, UpdateSource.UpgradeCode, "9.1.0");
        var (result, files) = await Download(bytes, Release(bytes));
        Assert.True(result.Success, result.Message);
        Assert.Equal(Path.Combine(_dir, "dl", "AquiteraGameBoosterUltimate-9.1.0-x64.msi"), result.FilePath);
        Assert.Equal(bytes, File.ReadAllBytes(result.FilePath!));
        Assert.Single(files);
    }

    [Fact]
    public async Task Download_with_the_wrong_hash_is_deleted()
    {
        var bytes = CreateMsi(UpdateSource.ProductName, UpdateSource.UpgradeCode, "9.1.0");
        var release = Release(bytes) with { Installer = Release(bytes).Installer! with { Sha256 = new string('A', 64) } };
        var (result, files) = await Download(bytes, release);
        Assert.False(result.Success);
        Assert.Contains("SHA-256 mismatch", result.Message);
        Assert.Empty(files);
    }

    [Fact]
    public async Task Truncated_or_oversized_download_is_deleted()
    {
        var bytes = CreateMsi(UpdateSource.ProductName, UpdateSource.UpgradeCode, "9.1.0");
        var bigger = Release(bytes) with { Installer = Release(bytes).Installer! with { Size = bytes.Length + 100 } };
        var (r1, f1) = await Download(bytes, bigger);
        Assert.False(r1.Success);
        Assert.Contains("Incomplete", r1.Message);
        Assert.Empty(f1);

        var smaller = Release(bytes) with { Installer = Release(bytes).Installer! with { Size = bytes.Length - 100 } };
        var (r2, f2) = await Download(bytes, smaller);
        Assert.False(r2.Success);
        Assert.Contains("larger than the published size", r2.Message);
        Assert.Empty(f2);
    }

    [Theory]
    [InlineData("Some Other Product", UpdateSource.UpgradeCode, "9.1.0", "not Aquitera Game Booster Ultimate")]
    [InlineData(UpdateSource.ProductName, "{00000000-0000-0000-0000-000000000000}", "9.1.0", "upgrade code")]
    [InlineData(UpdateSource.ProductName, UpdateSource.UpgradeCode, "9.0.0", "not 9.1.0")]
    public async Task Package_with_matching_hash_but_wrong_identity_is_refused(string product, string upgradeCode, string version, string expected)
    {
        // The hash matches what the (hypothetically compromised) release advertises, so only the package checks stop it.
        var bytes = CreateMsi(product, upgradeCode, version);
        var (result, files) = await Download(bytes, Release(bytes));
        Assert.False(result.Success);
        Assert.Contains(expected, result.Message);
        Assert.Empty(files);
    }

    [Fact]
    public async Task A_file_that_is_not_an_msi_is_refused()
    {
        var bytes = "MZ this is not a Windows Installer package"u8.ToArray();
        var (result, files) = await Download(bytes, Release(bytes));
        Assert.False(result.Success);
        Assert.Contains("Not a valid Windows Installer package", result.Message);
        Assert.Empty(files);
    }

    [Fact]
    public async Task Refuses_without_digest_or_outside_github_before_downloading()
    {
        var bytes = CreateMsi(UpdateSource.ProductName, UpdateSource.UpgradeCode, "9.1.0");
        var requests = 0;
        using var http = new HttpClient(new FakeHandler(_ => { requests++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }; }));
        var dl = new UpdateDownloader(http, Path.Combine(_dir, "dl"));

        var noDigest = Release(bytes) with { Installer = Release(bytes).Installer! with { Sha256 = null } };
        Assert.Contains("cannot be verified", (await dl.DownloadAsync(noDigest)).Message);

        var elsewhere = Release(bytes) with { Installer = Release(bytes).Installer! with { DownloadUrl = new Uri("https://example.com/a.msi") } };
        Assert.Contains("not hosted on github.com", (await dl.DownloadAsync(elsewhere)).Message);

        Assert.Equal(0, requests);
    }

    // ---------- Consistency with the installer ----------

    [Fact]
    public void Upgrade_code_matches_the_installer_source()
    {
        var wxs = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "Package.wxs"));
        Assert.Contains($"UpgradeCode=\"{UpdateSource.UpgradeCode.Trim('{', '}')}\"", wxs);
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "build-installer.ps1"));
        Assert.Contains("AquiteraGameBoosterUltimate-", script);
        Assert.Equal("AquiteraGameBoosterUltimate-0.3.0-x64.msi", GitHubUpdateChecker.InstallerFileName(new Version(0, 3, 0)));
    }

    // ---------- Real GitHub (one anonymous API request) ----------

    [Fact]
    public async Task Real_github_latest_release_is_readable()
    {
        using var http = GitHubUpdateChecker.CreateHttpClient(new Version(0, 3, 0));
        var result = await new GitHubUpdateChecker(http).CheckAsync(new Version(0, 0, 1));
        output.WriteLine($"{result.Status}: {result.Message}");
        if (result.Status == UpdateStatus.Failed && result.Message.Contains("60 per hour")) return; // GitHub's anonymous limit, not a defect
        Assert.Equal(UpdateStatus.Available, result.Status);
        var r = result.Release!;
        output.WriteLine($"latest {r.Tag}, installer {r.Installer?.Name}, {r.Installer?.Size} bytes, sha256 {r.Installer?.Sha256}");
        Assert.True(r.Version >= new Version(0, 2, 0));
        Assert.True(r.CanVerifyDownload, "the published installer must carry GitHub's SHA-256 digest");
    }

    // ---------- helpers ----------

    private async Task<(DownloadResult Result, string[] Files)> Download(byte[] served, ReleaseInfo release)
    {
        using var http = new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(served) }));
        var dir = Path.Combine(_dir, "dl");
        var result = await new UpdateDownloader(http, dir).DownloadAsync(release);
        return (result, Directory.Exists(dir) ? Directory.GetFiles(dir) : []);
    }

    private static ReleaseInfo Release(byte[] bytes)
    {
        var v = new Version(9, 1, 0);
        var name = GitHubUpdateChecker.InstallerFileName(v);
        return new ReleaseInfo(v, "v9.1.0", "test", "", new Uri(UpdateSource.ReleasesPage), null,
            new UpdateAsset(name, new Uri($"https://github.com/{UpdateSource.Repository}/releases/download/v9.1.0/{name}"),
                bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))));
    }

    /// <summary>Creates a minimal Windows Installer database with just a Property table (not installable; enough for the identity checks).</summary>
    private byte[] CreateMsi(string product, string upgradeCode, string version)
    {
        var path = Path.Combine(_dir, $"pkg-{Guid.NewGuid():N}.msi");
        Check(MsiOpenDatabase(path, 3 /* MSIDBOPEN_CREATE */, out var db));
        try
        {
            Exec(db, "CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` LONGCHAR NOT NULL PRIMARY KEY `Property`)");
            foreach (var (k, v) in new[] { ("ProductName", product), ("UpgradeCode", upgradeCode), ("ProductVersion", version) })
                Exec(db, $"INSERT INTO `Property` (`Property`, `Value`) VALUES ('{k}', '{v}')");
            Check(MsiDatabaseCommit(db));
        }
        finally { MsiCloseHandle(db); }
        return File.ReadAllBytes(path);

        static void Exec(IntPtr db, string sql)
        {
            Check(MsiDatabaseOpenView(db, sql, out var view));
            try { Check(MsiViewExecute(view, IntPtr.Zero)); }
            finally { MsiCloseHandle(view); }
        }
        static void Check(uint rc) { if (rc != 0) throw new InvalidOperationException($"msi.dll error {rc}"); }
    }

    private static string RepoRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = respond(request);
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiOpenDatabaseW")]
    private static extern uint MsiOpenDatabase(string path, nint persist, out IntPtr handle);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiDatabaseOpenViewW")]
    private static extern uint MsiDatabaseOpenView(IntPtr db, string query, out IntPtr view);
    [DllImport("msi.dll")] private static extern uint MsiViewExecute(IntPtr view, IntPtr record);
    [DllImport("msi.dll")] private static extern uint MsiDatabaseCommit(IntPtr db);
    [DllImport("msi.dll")] private static extern uint MsiCloseHandle(IntPtr handle);
}
