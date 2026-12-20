using Aquitera.GameBooster.Core.Localization;
using Aquitera.GameBooster.Backup;
using Aquitera.GameBooster.Hardware;
using CommunityToolkit.Mvvm.Input;

namespace Aquitera.GameBooster.UI.ViewModels;

public sealed record GameRow(string Name, string Platform, string InstallPath, string SizeText, string StorageText, string? Advice)
{
    public bool HasAdvice => Advice is not null;
}

public sealed class GamesViewModel : PageViewModel
{
    private readonly AppServices _s;
    private IReadOnlyList<GameRow> _games = [];
    private IReadOnlyList<string> _warnings = [];
    private string _summary = "";
    private bool _scanned;

    public GamesViewModel(AppServices s)
    {
        _s = s;
        ScanCommand = new AsyncRelayCommand(() => ScanAsync(refresh: true));
    }

    public override string Title => L.T("Game Library");
    public override string Glyph => "\uE7FC";

    public IAsyncRelayCommand ScanCommand { get; }
    public IReadOnlyList<GameRow> Games { get => _games; private set => SetProperty(ref _games, value); }
    public IReadOnlyList<string> Warnings { get => _warnings; private set => SetProperty(ref _warnings, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    public override Task ActivateAsync() => _scanned ? Task.CompletedTask : ScanAsync(refresh: false);

    private async Task ScanAsync(bool refresh)
    {
        IsBusy = true;
        Summary = L.T("Scanning Steam and Epic Games libraries…");
        try
        {
            var hardwareTask = _s.GetHardwareAsync();
            var result = await _s.GetGamesAsync(refresh);
            HardwareSnapshot? hw = null;
            try { hw = await hardwareTask; } catch (Exception ex) { _s.Logger.Error("Hardware detection failed during game scan", ex); }

            Games = result.Games.Select(g =>
            {
                var media = g.DriveLetter is char d && hw is not null ? hw.MediaTypeForDrive(d) : DiskMediaType.Unknown;
                return new GameRow(
                    g.Name,
                    g.Platform,
                    g.InstallPath,
                    g.SizeBytes is long b and > 0 ? Fmt.Bytes(b) : "",
                    media.Display(),
                    media == DiskMediaType.Hdd
                        ? L.T("Installed on a hard disk. Moving it to an SSD usually shortens loading and reduces texture-streaming stutter. Use the launcher's own Move feature.")
                        : null);
            }).ToList();
            Warnings = result.Warnings;
            var onHdd = Games.Count(g => g.HasAdvice);
            Summary = L.F("{0} game(s) found", Games.Count) + (onHdd > 0 ? " · " + L.F("{0} on a hard disk", onHdd) : "");
            _scanned = true;
            _s.Log(L.F("Game library scan: {0}", Summary));
        }
        finally { IsBusy = false; }
    }
}

public sealed record HistoryRow(string Time, string Title, string Action, string Details);

public sealed class HistoryViewModel : PageViewModel
{
    private readonly AppServices _s;
    private IReadOnlyList<HistoryRow> _rows = [];
    private string _backupSummary = "";

    public HistoryViewModel(AppServices s)
    {
        _s = s;
        RefreshCommand = new AsyncRelayCommand(ActivateAsync);
    }

    public override string Title => L.T("Optimization History");
    public override string Glyph => "\uE81C";

    public IAsyncRelayCommand RefreshCommand { get; }
    public IReadOnlyList<HistoryRow> Rows { get => _rows; private set => SetProperty(ref _rows, value); }
    public string BackupSummary { get => _backupSummary; private set => SetProperty(ref _backupSummary, value); }

    private static string ActionText(Core.History.HistoryAction a) => a switch
    {
        Core.History.HistoryAction.Applied => L.T("Applied"),
        Core.History.HistoryAction.ApplyFailedRolledBack => L.T("Failed, rolled back"),
        Core.History.HistoryAction.ApplyFailedRollbackIncomplete => L.T("Failed, rollback incomplete"),
        Core.History.HistoryAction.Restored => L.T("Restored"),
        Core.History.HistoryAction.RestoreFailed => L.T("Restore failed"),
        _ => L.T("Recovered after interruption"),
    };

    public override async Task ActivateAsync()
    {
        var (entries, journals) = await Task.Run(() => (_s.History.GetRecent(200), _s.Journals.LoadAll()));
        Rows = entries.Select(e => new HistoryRow(e.TimestampUtc.ToLocalTime().ToString("g"), L.T(e.Title), ActionText(e.Action), L.T(e.Details))).ToList();
        var restorable = journals.Journals.Count(j => j.Status is JournalStatus.Applied or JournalStatus.RestoreFailed);
        BackupSummary = L.F("{0} restorable backup(s) · {1} journal(s) on disk", restorable, journals.Journals.Count) +
                        (journals.CorruptFiles.Count > 0 ? " · " + L.F("{0} failed the integrity check", journals.CorruptFiles.Count) : "") +
                        " · " + L.F("stored in {0}", _s.Journals.RootPath);
    }
}
