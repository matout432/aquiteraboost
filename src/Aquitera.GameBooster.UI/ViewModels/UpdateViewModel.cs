using Aquitera.GameBooster.Core.Localization;
using System.Diagnostics;
using System.Windows;
using Aquitera.GameBooster.Updater;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aquitera.GameBooster.UI.ViewModels;

/// <summary>
/// Update check against the project's GitHub releases: at startup (setting, on by default) and on demand.
/// Never installs silently: the user clicks Download, confirms, then sees the MSI's own dialogs and UAC prompt.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    public const string CheckOnStartupSetting = "updates.checkOnStartup";
    public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(3);

    private readonly AppServices _s;
    private Version _current;
    private ReleaseInfo? _release;
    private string? _downloadedPath;
    private CancellationTokenSource? _downloadCts;

    public UpdateViewModel(AppServices services)
    {
        _s = services;
        _current = Version.TryParse(services.AppVersion, out var v) ? v : new Version(0, 0, 0);
        _statusText = L.T("Updates not checked yet.");
    }

    [ObservableProperty] private bool _isBannerVisible;
    [ObservableProperty] private string _bannerTitle = "";
    [ObservableProperty] private string _bannerText = "";
    [ObservableProperty] private string _bannerDetail = "";
    [ObservableProperty] private bool _canDownload;
    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private double _downloadProgress;
    [ObservableProperty] private bool _isChecking;
    [ObservableProperty] private string _statusText;

    public bool CheckOnStartup
    {
        get => _s.Settings.Get(CheckOnStartupSetting) != "false";
        set
        {
            _s.Settings.Set(CheckOnStartupSetting, value ? "true" : "false");
            OnPropertyChanged();
        }
    }

    public async Task StartupCheckAsync()
    {
        if (!CheckOnStartup)
        {
            StatusText = L.T("Automatic update check is off.");
            return;
        }
        await Task.Delay(StartupDelay); // let the window and the first page load first
        await CheckAsync(manual: false);
    }

    [RelayCommand]
    private Task CheckNow() => CheckAsync(manual: true);

    private async Task CheckAsync(bool manual)
    {
        if (IsChecking || IsDownloading) return;
        IsChecking = true;
        StatusText = L.T("Checking for updates…");
        try
        {
            var result = await new GitHubUpdateChecker(_s.UpdateHttp).CheckAsync(_current);
            _s.Logger.Info($"Update check: {result.Status} - {result.Message}");
            switch (result.Status)
            {
                case UpdateStatus.Available:
                    ShowAvailable(result.Release!);
                    StatusText = L.F("Version {0} available.", result.Release!.Version.ToString(3));
                    _s.Log(result.Message);
                    break;
                case UpdateStatus.UpToDate:
                    StatusText = L.F("Up to date · checked {0:t}", DateTime.Now);
                    if (manual) _s.Log(result.Message);
                    break;
                default:
                    StatusText = L.T("Update check failed.");
                    if (manual) _s.Log(L.F("Update check failed: {0}", result.Message));
                    break;
            }
        }
        catch (Exception ex)
        {
            _s.Logger.Error("Update check failed", ex);
            StatusText = L.T("Update check failed.");
            if (manual) _s.Log(L.F("Update check failed: {0}", ex.Message));
        }
        finally { IsChecking = false; }
    }

    /// <summary>UI snapshot only: runs the real check while pretending to be an older build. Returns whether the banner is shown.</summary>
    internal async Task<bool> CheckAsIfVersionAsync(Version pretend)
    {
        var real = _current;
        _current = pretend;
        try { await CheckAsync(manual: true); }
        finally { _current = real; }
        return IsBannerVisible;
    }
    private void ShowAvailable(ReleaseInfo release)
    {
        _release = release;
        _downloadedPath = null;
        BannerTitle = L.F("Update available: version {0}", release.Version.ToString(3));
        var date = release.PublishedAt is { } p ? L.F(", published {0:d}", p.LocalDateTime) : "";
        BannerText = L.F("You have version {0}{1}. Your settings, history and backups are kept.", _current.ToString(3), date);
        CanDownload = release.CanVerifyDownload;
        BannerDetail = release.Installer is null
            ? L.T("This release has no Windows installer attached; see the release page.")
            : release.CanVerifyDownload
                ? $"{release.Installer.Name} · {Fmt.Bytes(release.Installer.Size)} · " + L.T("checked against the SHA-256 published by GitHub before installing.")
                : L.T("GitHub published no SHA-256 for this installer, so Aquitera will not install it itself; download it from the release page.");
        IsBannerVisible = true;
    }

    [RelayCommand]
    private async Task DownloadAndInstall()
    {
        if (_release is null || IsDownloading) return;

        if (_downloadedPath is null || !File.Exists(_downloadedPath))
        {
            IsDownloading = true;
            DownloadProgress = 0;
            BannerDetail = L.T("Downloading…");
            _downloadCts = new CancellationTokenSource();
            try
            {
                var progress = new Progress<double>(p => DownloadProgress = p);
                var downloader = new UpdateDownloader(_s.UpdateHttp, Path.Combine(_s.DataDirectory, "updates"));
                var result = await downloader.DownloadAsync(_release, progress, _downloadCts.Token);
                _s.Logger.Info($"Update download: {result.Success} - {result.Message}");
                if (!result.Success)
                {
                    BannerDetail = result.Message;
                    _s.Log(L.F("Update download refused or failed: {0}", result.Message));
                    return;
                }
                _downloadedPath = result.FilePath;
                BannerDetail = result.Message;
                _s.Log(L.F("Update {0} downloaded and verified.", _release.Version.ToString(3)));
            }
            catch (OperationCanceledException)
            {
                BannerDetail = L.T("Download cancelled.");
                return;
            }
            finally
            {
                IsDownloading = false;
                _downloadCts?.Dispose();
                _downloadCts = null;
            }
        }

        var answer = MessageBox.Show(Application.Current.MainWindow!,
            L.F("Install Aquitera {0} now?", _release.Version.ToString(3)) + "\n\n" +
            L.T("Aquitera will close and the installer will open. Windows will ask for administrator permission.") + "\n" +
            L.T("Your settings, gaming sessions and optimization backups are kept."),
            L.T("Install update"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        var logPath = Path.Combine(_s.DataDirectory, "logs", $"update-{_release.Version.ToString(3)}.log");
        try
        {
            UpdateInstaller.Launch(_downloadedPath!, logPath);
        }
        catch (Exception ex)
        {
            _s.Logger.Error("Could not start the installer", ex);
            BannerDetail = L.F("Could not start the installer: {0}", ex.Message);
            return;
        }
        _s.Logger.Info($"Installer started for {_release.Version.ToString(3)}; closing the app.");
        Application.Current.Shutdown();
    }

    [RelayCommand]
    private void CancelDownload() => _downloadCts?.Cancel();

    [RelayCommand]
    private void OpenReleasePage()
    {
        var url = _release?.PageUrl ?? new Uri(UpdateSource.ReleasesPage);
        Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose();
    }

    [RelayCommand]
    private void Dismiss()
    {
        _downloadCts?.Cancel();
        IsBannerVisible = false;
    }
}
