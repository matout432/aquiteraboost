using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Aquitera.GameBooster.Audio;
using CommunityToolkit.Mvvm.Input;

namespace Aquitera.GameBooster.UI.ViewModels;

public sealed record AudioSettingRow(string Setting, string Value, string Why, string BasisText, Brush BasisBrush);

public sealed record SourceLink(string Title, string Url, IRelayCommand OpenCommand);

public sealed record GameAudioRow(
    string Name,
    string PresenceText,
    Brush PresenceBrush,
    string SpatialNote,
    bool HasSpatialNote,
    IReadOnlyList<AudioSettingRow> Settings,
    IReadOnlyList<string> Notes,
    IReadOnlyList<SourceLink> Sources);

/// <summary>
/// Game Audio page: reads the audio setup (documented Windows APIs, read-only), runs the competitive-audio
/// rules and shows sourced per-game settings. The only change it can make is the communications-ducking
/// optimization, through the same backed-up, restorable path as the Windows Optimization page.
/// </summary>
public sealed class GameAudioViewModel : PageViewModel
{
    private static readonly Brush Ok = Frozen("#34D399"), Accent = Frozen("#2F7BFF"), Cyan = Frozen("#22D3EE"), Muted = Frozen("#8A93A6");
    private readonly AppServices _s;
    private readonly OptimizationPageViewModel _optimizations;
    private IReadOnlyList<KeyValueRow> _device = [];
    private IReadOnlyList<FindingRow> _findings = [];
    private IReadOnlyList<GameAudioRow> _games = [];
    private IReadOnlyList<AudioSettingRow> _general = [];
    private string _status = "Reading the audio setup…", _findingsStatus = "", _catalogText = "";
    private bool _loaded;

    public GameAudioViewModel(AppServices s, OptimizationPageViewModel optimizations)
    {
        _s = s;
        _optimizations = optimizations;
        DuckingItem = optimizations.Items.FirstOrDefault(i => i.Definition.Id == "audio.communications-ducking-off");
        if (DuckingItem is not null)
            DuckingItem.PropertyChanged += OnDuckingChanged;
        CheckCommand = new AsyncRelayCommand(LoadAsync, () => !IsBusy);
        OpenSoundSettingsCommand = new RelayCommand(() => Launch("ms-settings:sound"));
        OpenClassicSoundCommand = new RelayCommand(() => Launch("control.exe", "mmsys.cpl"));
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IsBusy)) CheckCommand.NotifyCanExecuteChanged(); };
    }

    public override string Title => "Game Audio";
    public override string Glyph => "\uE767";

    public IAsyncRelayCommand CheckCommand { get; }
    public IRelayCommand OpenSoundSettingsCommand { get; }
    public IRelayCommand OpenClassicSoundCommand { get; }
    public OptimizationItemViewModel? DuckingItem { get; }
    public bool HasDuckingItem => DuckingItem is not null;

    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public IReadOnlyList<KeyValueRow> Device { get => _device; private set => SetProperty(ref _device, value); }
    public IReadOnlyList<FindingRow> Findings { get => _findings; private set => SetProperty(ref _findings, value); }
    public string FindingsStatus { get => _findingsStatus; private set => SetProperty(ref _findingsStatus, value); }
    public IReadOnlyList<GameAudioRow> Games { get => _games; private set => SetProperty(ref _games, value); }
    public IReadOnlyList<AudioSettingRow> General { get => _general; private set => SetProperty(ref _general, value); }
    public string CatalogText { get => _catalogText; private set => SetProperty(ref _catalogText, value); }

    public override Task ActivateAsync()
    {
        _optimizations.RefreshCommand.Execute(null); // ducking state for the card below
        return _loaded ? Task.CompletedTask : LoadAsync();
    }

    private void OnDuckingChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Re-run the rules once an apply/restore from this page (or the optimization page) has finished.
        if (e.PropertyName == nameof(OptimizationItemViewModel.State) && _loaded && !IsBusy) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        IsBusy = true;
        Status = "Reading the audio setup…";
        try
        {
            var catalog = _s.AudioCatalog;
            var library = await _s.GetGamesAsync();
            var (audio, running) = await Task.Run(() => (_s.AudioInspector.Inspect(), GameAudioMatcher.RunningExecutables()));
            var matches = GameAudioMatcher.Match(catalog.Games, library.Games, running);
            var findings = CompetitiveAudioAdvisor.Analyze(audio, matches);

            Device = BuildDevice(audio);
            Findings = findings.Select(FindingRows.From).ToList();
            FindingsStatus = findings.Count == 0
                ? "No issue found: stereo output at full quality, no stacked spatial processing, mono off, voice chat does not lower game sound."
                : $"{findings.Count} finding(s). Facts were read from this PC; recommendations are advice.";
            var headWorn = audio.DefaultOutput?.FormFactor.IsHeadWorn() ?? true;
            General = catalog.General.Select(r => Row(r, headWorn)).ToList();
            Games = matches.Select(m => BuildGame(m, audio.DefaultOutput, headWorn)).ToList();
            CatalogText = string.Create(CultureInfo.CurrentCulture,
                $"{catalog.Games.Count} games · profiles reviewed {catalog.Reviewed:d}. \"Publisher\": documented by the game's publisher. \"Community\": several independent guides agree. Aquitera does not edit game files: change these in each game's audio menu.");
            foreach (var w in audio.Warnings) _s.Logger.Info($"Audio: {w}");
            foreach (var f in findings) _s.Logger.Info($"Audio finding {f.Id}: {string.Join(" | ", f.MeasuredFacts)}");
            Status = $"Checked {audio.CollectedUtc.ToLocalTime():T}" + (audio.Warnings.Count > 0 ? $" · {string.Join(" ", audio.Warnings)}" : "");
            _loaded = true;
        }
        catch (Exception ex)
        {
            _s.Logger.Error("Game audio check failed", ex);
            Status = $"The audio setup could not be read: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    private static IReadOnlyList<KeyValueRow> BuildDevice(AudioSnapshot a)
    {
        var rows = new List<KeyValueRow>();
        if (a.DefaultOutput is { } o)
        {
            rows.Add(new("Output device", o.FriendlyName));
            rows.Add(new("Type", o.FormFactor.Display()));
            rows.Add(new("Shared format", o.SampleRateHz is int r
                ? string.Create(CultureInfo.CurrentCulture, $"{r:N0} Hz · {o.Channels} channel(s) · {o.BitsPerSample}-bit")
                : "unknown"));
            rows.Add(new("Spatial sound", o.Spatial switch
            {
                SpatialAudioState.Active => $"on (renderer offers {o.SpatialMaxDynamicObjects} dynamic objects)",
                SpatialAudioState.Off => "off",
                _ => "unknown",
            }));
        }
        else rows.Add(new("Output device", "none enabled"));
        if (a.DefaultCommunicationsOutput is { } c && c.Id != a.DefaultOutput?.Id)
            rows.Add(new("Voice chat output", $"{c.FriendlyName} ({(c.SampleRateHz is int cr ? cr.ToString("N0", CultureInfo.CurrentCulture) + " Hz" : "?")})"));
        rows.Add(new("Mono audio", a.MonoAudioOn switch { true => "on", false => "off", _ => "unknown" }));
        rows.Add(new("When voice chat starts", a.DuckingPreference switch
        {
            3 => "do nothing (game volume unchanged)",
            0 => "mute all other sounds",
            2 => "reduce other sounds by 50 %",
            _ => "reduce other sounds by 80 % (Windows default)",
        }));
        return rows;
    }

    private GameAudioRow BuildGame(GameAudioMatch m, AudioEndpointInfo? output, bool headWorn)
    {
        var p = m.Profile;
        var (presence, brush) = m.Presence switch
        {
            GameAudioPresence.Running => ("Running now", Ok),
            GameAudioPresence.Installed => ($"Installed · {m.Platform}", Cyan),
            _ => (p.LibraryIds.Count == 0 ? "Not running (detected while it runs)" : "Not detected", Muted),
        };
        var note = !p.HasOwnSpatialOption || output is null ? ""
            : !headWorn ? $"Your output is {output.FormFactor.Display()}: leave {p.OwnSpatialOption} off, it is designed for headphones."
            : output.Spatial == SpatialAudioState.Active ? $"Windows spatial sound is on: use either it or {p.OwnSpatialOption}, not both."
            : output.Spatial == SpatialAudioState.Off ? $"Windows spatial sound is off, so {p.OwnSpatialOption} will be the only spatial processing."
            : "";
        return new GameAudioRow(p.Name, presence, brush, note, note.Length > 0,
            p.Settings.Select(r => Row(r, headWorn)).ToList(),
            p.Notes,
            p.Sources.Select(src => new SourceLink(src.Title, src.Url, new RelayCommand(() => Launch(src.Url)))).ToList());
    }

    private static AudioSettingRow Row(AudioSettingRecommendation r, bool headWorn) => new(
        r.HeadWornOnly && !headWorn ? $"{r.Setting} (headphones only)" : r.Setting,
        r.Value,
        r.Why,
        r.Basis == RecommendationBasis.Publisher ? "Publisher" : "Community",
        r.Basis == RecommendationBasis.Publisher ? Ok : Accent);

    private void Launch(string target, string? args = null)
    {
        // Only https links from the validated catalog and Windows' own settings pages are opened.
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, Arguments = args ?? "" })?.Dispose(); }
        catch (Exception ex)
        {
            _s.Logger.Error($"Could not open {target}", ex);
            MessageBox.Show(Application.Current.MainWindow, $"Could not open {target}: {ex.Message}", "Aquitera", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
