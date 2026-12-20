using System.Collections.ObjectModel;
using System.Windows;
using Aquitera.GameBooster.Backup;
using Aquitera.GameBooster.Core.Localization;
using Aquitera.GameBooster.Core.Logging;
using Aquitera.GameBooster.Core.Optimization;
using Aquitera.GameBooster.Database;
using Aquitera.GameBooster.Engine;
using Aquitera.GameBooster.Games;
using Aquitera.GameBooster.Hardware;
using Aquitera.GameBooster.Monitoring;
using Aquitera.GameBooster.Optimizer;

namespace Aquitera.GameBooster.UI;

/// <summary>Composition root: the single place where modules are created and wired together.</summary>
public sealed class AppServices
{
    private readonly object _hardwareGate = new();
    private Task<HardwareSnapshot>? _hardware;

    public required string DataDirectory { get; init; }
    public required IAppLogger Logger { get; init; }
    public required AquiteraDatabase Database { get; init; }
    public required HistoryRepository History { get; init; }
    public required JournalStore Journals { get; init; }
    public required TransactionalExecutor Executor { get; init; }
    public required IReadOnlyList<OptimizationDefinition> Catalog { get; init; }
    public required SystemMonitor Monitor { get; init; }

    /// <summary>Read-only audio inspection (documented Windows APIs).</summary>
    public Audio.IAudioInspector AudioInspector { get; init; } = new Audio.WindowsAudioInspector();

    private readonly Lazy<Audio.GameAudioCatalog> _audioCatalog = new(Audio.GameAudioCatalog.LoadEmbedded);
    /// <summary>Sourced per-game audio recommendations shipped with the app (validated on load).</summary>
    public Audio.GameAudioCatalog AudioCatalog => _audioCatalog.Value;
    public required GameLibraryService Games { get; init; }
    public required bool IsElevated { get; init; }
    public required SessionRepository Sessions { get; init; }
    public required SettingsRepository Settings { get; init; }
    public required string AppVersion { get; init; }

    /// <summary>Where the user places PresentMon. Created at startup.</summary>
    public required string ToolsDirectory { get; init; }

    /// <summary>Created after construction because it needs the services themselves.</summary>
    public GamingSessionRecorder Recorder { get; private set; } = null!;

    public const string AutoRecordSetting = "sessions.autoRecord";
    public const string StartAsAdminSetting = "startup.runAsAdmin";
    public const string PresentMonPathSetting = "presentmon.path";
    public const string LanguageSetting = "ui.language"; // system | en | fr

    /// <summary>One HTTP client for update checks and downloads (GitHub only).</summary>
    public System.Net.Http.HttpClient UpdateHttp => _updateHttp ??= Updater.GitHubUpdateChecker.CreateHttpClient(
        Version.TryParse(AppVersion, out var v) ? v : new Version(0, 0, 0));
    private System.Net.Http.HttpClient? _updateHttp;
    /// <summary>Newest first. Only touched on the UI thread.</summary>
    public ObservableCollection<string> Activity { get; } = [];

    public static AppServices Create(string? languageOverride = null)
    {
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aquitera", "GameBooster");
        Directory.CreateDirectory(dataDir);
        var toolsDir = Path.Combine(dataDir, "tools");
        Directory.CreateDirectory(toolsDir);

        var version = typeof(AppServices).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        var logger = new RotatingFileLogger(Path.Combine(dataDir, "logs", "aquitera.log"));
        var db = new AquiteraDatabase(Path.Combine(dataDir, "aquitera.db"));
        var schema = db.Migrate();
        var history = new HistoryRepository(db);
        var journals = new JournalStore(Path.Combine(dataDir, "backups"));
        var elevated = Elevation.IsElevated();
        logger.Info($"Starting v{version}, schema v{schema}, elevated={elevated}");

        // Language first: catalog texts and every page are built in it. Changing it applies after a restart.
        var settings = new SettingsRepository(db);
        L.SetLanguage(L.Resolve(languageOverride ?? settings.Get(LanguageSetting)));
        logger.Info($"UI language: {L.Language}");

        var sessions = new SessionRepository(db);
        var abandoned = sessions.CloseAbandoned();
        if (abandoned > 0) logger.Warn($"{abandoned} gaming session(s) from a previous run were marked Interrupted.");

        var services = new AppServices
        {
            DataDirectory = dataDir,
            ToolsDirectory = toolsDir,
            AppVersion = version,
            Logger = logger,
            Database = db,
            History = history,
            Journals = journals,
            Executor = new TransactionalExecutor(journals, new SnapshotRestorer(), history, Elevation.IsElevated),
            Catalog = OptimizationCatalog.CreateDefault(),
            Monitor = new SystemMonitor(),
            Games = GameLibraryService.CreateDefault(),
            IsElevated = elevated,
            Sessions = sessions,
            Settings = settings,
        };
        services.Recorder = new GamingSessionRecorder(sessions, new SessionRecorderContext
        {
            AppVersion = version,
            Games = services.KnownGames,
            Hardware = () => services._hardware is { IsCompletedSuccessfully: true } t ? t.Result : null,
            ActiveOptimizations = services.ActiveOptimizationIds,
            PowerPlan = () => NativePower.GetActiveScheme() is var g ? NativePower.GetFriendlyName(g) ?? g.ToString("D") : null,
            PresentMon = services.CheckPresentMon,
        }, logger);
        return services;
    }

    /// <summary>On by default: the app asks for administrator rights (UAC) when it starts, so every optimization is available.</summary>
    public bool StartAsAdmin
    {
        get => Settings.Get(StartAsAdminSetting) != "false";
        set => Settings.Set(StartAsAdminSetting, value ? "true" : "false");
    }
    public bool AutoRecord
    {
        get => Settings.Get(AutoRecordSetting) != "false"; // on by default: costs one process list every 3 s
        set
        {
            Settings.Set(AutoRecordSetting, value ? "true" : "false");
            if (value) Recorder.Start(); else Recorder.Stop();
        }
    }

    private IReadOnlyList<GameInstall> KnownGames() =>
        _games is { IsCompletedSuccessfully: true } t ? t.Result.Games : [];

    /// <summary>IDs of catalog optimizations whose target values are currently in place (whoever set them).</summary>
    public IReadOnlyList<string> ActiveOptimizationIds()
    {
        var ids = new List<string>();
        foreach (var d in Catalog)
        {
            try { if (Executor.Evaluate(d, out _) == OptimizationState.Applied) ids.Add(d.Id); }
            catch (Exception ex) { Logger.Error($"Evaluate {d.Id} failed", ex); }
        }
        return ids;
    }

    /// <summary>
    /// PresentMon is launched only if it exists, carries a valid Authenticode signature from Intel,
    /// and this account may start ETW sessions. Otherwise the reason is returned and FPS is reported as not captured.
    /// </summary>
    public PresentMonAvailability CheckPresentMon()
    {
        var info = PresentMonLocator.Locate(Settings.Get(PresentMonPathSetting), [ToolsDirectory, Path.Combine(AppContext.BaseDirectory, "tools")]);
        if (info is null)
            return new PresentMonAvailability(null, L.F("PresentMon is not installed. Put the PresentMon console executable from Intel's official GitHub releases in {0}.", ToolsDirectory));
        if (!info.Signature.IsTrusted)
            return new PresentMonAvailability(null, L.F("{0} was found but refused: {1}.", Path.GetFileName(info.Path), info.Signature.Status));
        if (!string.Equals(info.Signature.Organization, "Intel Corporation", StringComparison.OrdinalIgnoreCase))
            return new PresentMonAvailability(null, L.F("{0} was found but refused: it is signed by {1}, not Intel Corporation.", Path.GetFileName(info.Path), info.Signature.Organization ?? L.T("an unknown publisher")));
        if (!Security.Privileges.CanUseEtwTracing())
            return new PresentMonAvailability(null, L.F("PresentMon {0} is ready, but frame capture needs administrator rights or membership of the Windows group \"Performance Log Users\".", info.Version));
        return new PresentMonAvailability(info.Path, L.F("PresentMon {0} (signed by Intel Corporation) is ready.", info.Version));
    }

    /// <summary>Hardware detection is slow (WMI): run once in the background and share the result.</summary>
    public Task<HardwareSnapshot> GetHardwareAsync(bool refresh = false)
    {
        lock (_hardwareGate)
        {
            if (_hardware is null || refresh || _hardware.IsFaulted)
                _hardware = Task.Run(() => new WmiHardwareDetector().Detect());
            return _hardware;
        }
    }

    private readonly object _gamesGate = new();
    private Task<ScanResult>? _games;

    /// <summary>Game library scan, shared between pages. Pass refresh=true to rescan.</summary>
    public Task<ScanResult> GetGamesAsync(bool refresh = false)
    {
        lock (_gamesGate)
        {
            if (_games is null || refresh || _games.IsFaulted)
                _games = Task.Run(Games.ScanAll);
            return _games;
        }
    }

    public void Log(string message)
    {
        Logger.Info(message);
        var line = $"{DateTime.Now:HH:mm:ss}  {message}";
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        dispatcher.BeginInvoke(() =>
        {
            Activity.Insert(0, line);
            while (Activity.Count > 200) Activity.RemoveAt(Activity.Count - 1);
        });
    }
}
