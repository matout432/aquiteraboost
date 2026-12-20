using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Aquitera.GameBooster.Benchmark;
using Aquitera.GameBooster.Core.Localization;
using Aquitera.GameBooster.Core.Sessions;
using Aquitera.GameBooster.Engine;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aquitera.GameBooster.UI.ViewModels;

public static class SessionFmt
{
    public static string Fps(double? v) => v is double d ? d.ToString("0", CultureInfo.CurrentCulture) : "—";
    public static string Ms(double? v) => v is double d ? $"{d.ToString("0.00", CultureInfo.CurrentCulture)} ms" : "—";
    public static string Pct(double? v) => v is double d ? $"{d.ToString("0", CultureInfo.CurrentCulture)}%" : "—";

    public static string Duration(TimeSpan? t) => t is not { } d ? "—"
        : d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes:00} min"
        : d.TotalMinutes >= 1 ? $"{(int)d.TotalMinutes} min {d.Seconds:00} s"
        : $"{d.Seconds} s";

    /// <summary>Session status as shown; stored statuses stay English in the database.</summary>
    public static string Status(string status) => status switch
    {
        SessionStatus.Completed => L.T("Completed"),
        SessionStatus.Recording => L.T("Recording"),
        SessionStatus.Interrupted => L.T("Interrupted"),
        _ => status,
    };

    public static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public static readonly Brush Ok = Frozen("#34D399"), Warn = Frozen("#F5A524"), Muted = Frozen("#8A93A6"), Text = Frozen("#E6E9F0");
}

public sealed class SessionRow(GamingSession session) : ObservableObject
{
    private bool _isChecked;

    public GamingSession Session { get; } = session;
    public string Game => Session.GameName;
    public string Started => Session.StartedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    public string Duration => SessionFmt.Duration(Session.Duration);
    public string AverageFps => Session.Summary?.Frames is { } f ? $"{SessionFmt.Fps(f.AverageFps)} FPS" : L.T("FPS not captured");
    public string Lows => Session.Summary?.Frames is { } f ? L.F("1% low {0} · 0.1% low {1}", SessionFmt.Fps(f.Low1PercentFps), SessionFmt.Fps(f.Low01PercentFps)) : "";
    public string StatusText => Session.Status == SessionStatus.Completed ? "" : SessionFmt.Status(Session.Status);
    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
}

public sealed record MetricRow(string Name, string Before, string After, string Delta, Brush DeltaBrush);

public sealed class SessionsViewModel : PageViewModel
{
    private const double ChartWidth = 600, ChartHeight = 100;
    private readonly AppServices _s;
    private readonly DispatcherTimer _timer;

    private string _recorderTitle = "", _recorderDetail = "", _liveFps = "", _presentMonText = "", _comparisonSummary = "", _chartTitle = "", _chartScale = "";
    private bool _presentMonReady;
    private SessionRow? _selected;
    private IReadOnlyList<KeyValueRow> _details = [];
    private IReadOnlyList<MetricRow> _comparison = [];
    private IReadOnlyList<string> _comparisonWarnings = [];
    private PointCollection _chartPoints = [];

    public SessionsViewModel(AppServices s)
    {
        _s = s;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => UpdateRecorder();
        _s.Recorder.SessionCompleted += session => Application.Current?.Dispatcher.BeginInvoke(() => { _ = LoadAsync(); });
        CompareCommand = new RelayCommand(Compare, () => Rows.Count(r => r.IsChecked) == 2);
        DeleteCommand = new RelayCommand(Delete, () => Selected is not null);
        RecheckCommand = new AsyncRelayCommand(CheckPresentMonAsync);
        OpenToolsFolderCommand = new RelayCommand(() => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_s.ToolsDirectory}\"") { UseShellExecute = true }));
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
    }

    public override string Title => L.T("Sessions & FPS");
    public override string Glyph => "\uE9D9";

    public ObservableCollection<SessionRow> Rows { get; } = [];
    public IRelayCommand CompareCommand { get; }
    public IRelayCommand DeleteCommand { get; }
    public IAsyncRelayCommand RecheckCommand { get; }
    public IRelayCommand OpenToolsFolderCommand { get; }
    public IAsyncRelayCommand RefreshCommand { get; }
    public string ToolsDirectory => _s.ToolsDirectory;

    public bool AutoRecord
    {
        get => _s.AutoRecord;
        set
        {
            _s.AutoRecord = value;
            _s.Log(value ? L.T("Automatic session recording turned on.") : L.T("Automatic session recording turned off."));
            OnPropertyChanged();
            UpdateRecorder();
        }
    }

    public string RecorderTitle { get => _recorderTitle; private set => SetProperty(ref _recorderTitle, value); }
    public string RecorderDetail { get => _recorderDetail; private set => SetProperty(ref _recorderDetail, value); }
    public string LiveFps { get => _liveFps; private set => SetProperty(ref _liveFps, value); }
    public string PresentMonText { get => _presentMonText; private set => SetProperty(ref _presentMonText, value); }
    public bool PresentMonReady { get => _presentMonReady; private set { SetProperty(ref _presentMonReady, value); OnPropertyChanged(nameof(PresentMonBrush)); } }
    public Brush PresentMonBrush => PresentMonReady ? SessionFmt.Ok : SessionFmt.Warn;

    public SessionRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            DeleteCommand.NotifyCanExecuteChanged();
            _ = ShowDetailsAsync(value);
        }
    }

    public IReadOnlyList<KeyValueRow> Details { get => _details; private set => SetProperty(ref _details, value); }
    public PointCollection ChartPoints { get => _chartPoints; private set => SetProperty(ref _chartPoints, value); }
    public string ChartTitle { get => _chartTitle; private set => SetProperty(ref _chartTitle, value); }
    public string ChartScale { get => _chartScale; private set => SetProperty(ref _chartScale, value); }
    public IReadOnlyList<MetricRow> Comparison { get => _comparison; private set => SetProperty(ref _comparison, value); }
    public IReadOnlyList<string> ComparisonWarnings { get => _comparisonWarnings; private set => SetProperty(ref _comparisonWarnings, value); }
    public string ComparisonSummary { get => _comparisonSummary; private set => SetProperty(ref _comparisonSummary, value); }
    public bool HasSessions => Rows.Count > 0;

    public override async Task ActivateAsync()
    {
        _timer.Start();
        UpdateRecorder();
        await CheckPresentMonAsync();
        await LoadAsync();
    }

    public override void Deactivate() => _timer.Stop();

    private async Task CheckPresentMonAsync()
    {
        var status = await Task.Run(_s.CheckPresentMon);
        PresentMonReady = status.Path is not null;
        PresentMonText = status.Reason;
    }

    private void UpdateRecorder()
    {
        var st = _s.Recorder.Status;
        if (st.GameName is null)
        {
            RecorderTitle = st.Watching ? L.T("Waiting for a game") : L.T("Automatic recording is off");
            RecorderDetail = st.Watching
                ? L.T("A session starts by itself when a game from your library is launched, and is saved when it closes.")
                : L.T("Turn it on to record FPS and system load each time you play.");
            LiveFps = "";
            return;
        }
        RecorderTitle = L.F("Recording: {0}", st.GameName);
        var elapsed = st.StartedUtc is DateTime t ? SessionFmt.Duration(DateTime.UtcNow - t) : "";
        RecorderDetail = $"{elapsed} · {st.FrameCapture}{(st.FramesCaptured > 0 ? " " + L.F("{0:N0} frames so far.", st.FramesCaptured) : "")}";
        LiveFps = st.LiveFps is double f ? $"{f:0} FPS" : "";
    }

    private async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var sessions = await Task.Run(() => _s.Sessions.GetRecent(200));
            var selectedId = Selected?.Session.Id;
            foreach (var r in Rows) r.PropertyChanged -= OnRowChanged;
            Rows.Clear();
            foreach (var s in sessions)
            {
                var row = new SessionRow(s);
                row.PropertyChanged += OnRowChanged;
                Rows.Add(row);
            }
            OnPropertyChanged(nameof(HasSessions));
            Selected = Rows.FirstOrDefault(r => r.Session.Id == selectedId) ?? Rows.FirstOrDefault();
            CompareCommand.NotifyCanExecuteChanged();
        }
        finally { IsBusy = false; }
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionRow.IsChecked)) CompareCommand.NotifyCanExecuteChanged();
    }

    private async Task ShowDetailsAsync(SessionRow? row)
    {
        if (row is null) { Details = []; ChartPoints = []; ChartTitle = ""; ChartScale = ""; return; }
        var s = row.Session;
        var rows = new List<KeyValueRow>
        {
            new(L.T("Game"), s.GameName),
            new(L.T("Played"), $"{row.Started} · {row.Duration}{(s.Status != SessionStatus.Completed ? $" · {SessionFmt.Status(s.Status)}" : "")}"),
        };
        var f = s.Summary?.Frames;
        if (f is not null)
        {
            rows.Add(new(L.T("Average FPS"), L.F("{0} ({1:N0} frames over {2:0} s)", SessionFmt.Fps(f.AverageFps), f.FrameCount, f.DurationSeconds)));
            rows.Add(new(L.T("1% low"), f.Low1PercentFps is null ? L.T("needs at least 100 frames") : L.F("{0} FPS (99th percentile frame time {1})", SessionFmt.Fps(f.Low1PercentFps), SessionFmt.Ms(f.P99FrameTimeMs))));
            rows.Add(new(L.T("0.1% low"), f.Low01PercentFps is null ? L.T("needs at least 1,000 frames") : L.F("{0} FPS (99.9th percentile {1})", SessionFmt.Fps(f.Low01PercentFps), SessionFmt.Ms(f.P999FrameTimeMs))));
            rows.Add(new(L.T("Frame time"), L.F("median {0} · 95th percentile {1} · worst {2}", SessionFmt.Ms(f.MedianFrameTimeMs), SessionFmt.Ms(f.P95FrameTimeMs), SessionFmt.Ms(f.MaxFrameTimeMs))));
            rows.Add(new(L.T("Stability"), L.F("{0} stutter(s) ({1:0.0}/min) · frame time variation {2:0.0}%", f.StutterCount, f.StuttersPerMinute, f.FrameTimeVariation * 100)));
        }
        rows.Add(new(L.T("Frame capture"), s.Summary?.FrameCaptureStatus ?? L.T("Session not finished.")));
        if (s.Summary?.System is { } sys)
        {
            rows.Add(new(L.T("CPU load"), L.F("average {0} · peak {1}", SessionFmt.Pct(sys.AverageCpuPercent), SessionFmt.Pct(sys.MaxCpuPercent))));
            rows.Add(new(L.T("GPU load"), L.F("average {0} · peak {1} (busiest engine)", SessionFmt.Pct(sys.AverageGpuPercent), SessionFmt.Pct(sys.MaxGpuPercent))));
            if (sys.AverageMemoryUsedBytes is long m) rows.Add(new(L.T("RAM in use"), L.F("average {0} (whole system)", Fmt.Bytes(m))));
            if (sys.MaxVramUsedBytes is long v) rows.Add(new(L.T("VRAM in use"), L.F("peak {0} (dedicated, all applications)", Fmt.Bytes(v))));
        }
        if (s.Conditions is { } c)
            rows.Add(new(L.T("Conditions"), L.F("{0} · driver {1} · {2}×{3} @ {4} Hz desktop · power plan {5}",
                c.GpuName, c.GpuDriver, c.DesktopResolutionX, c.DesktopResolutionY, c.DesktopRefreshHz, c.PowerPlan)));
        rows.Add(new(L.T("Optimizations in place"), s.ActiveOptimizations.Count > 0
            ? string.Join(", ", s.ActiveOptimizations.Select(id => _s.Catalog.FirstOrDefault(d => d.Id == id)?.Title ?? id))
            : L.T("none from the Aquitera catalog")));
        Details = rows;

        var samples = await Task.Run(() => _s.Sessions.GetSamples(s.Id));
        if (!ReferenceEquals(row, Selected)) return;
        var hasFps = samples.Any(x => x.Fps is not null);
        var values = samples.Select(x => hasFps ? x.Fps : x.CpuPercent).ToList();
        var measured = values.OfType<double>().ToList();
        if (measured.Count < 2) { ChartPoints = []; ChartTitle = L.T("Not enough samples for a chart."); ChartScale = ""; return; }

        var max = hasFps ? Math.Max(10, measured.Max() * 1.1) : 100;
        var points = new PointCollection();
        for (var i = 0; i < values.Count; i++)
            if (values[i] is double v)
                points.Add(new Point(i * ChartWidth / (values.Count - 1), ChartHeight - v / max * ChartHeight));
        points.Freeze();
        ChartPoints = points;
        ChartTitle = hasFps ? L.T("FPS, one point per second") : L.T("CPU load, one point per second (no FPS data in this session)");
        ChartScale = hasFps ? L.F("top of chart = {0:0} FPS", max) : L.T("top of chart = 100%");
    }

    private void Compare()
    {
        var picked = Rows.Where(r => r.IsChecked).Select(r => r.Session).ToList();
        if (picked.Count != 2) return;
        var c = SessionComparer.Compare(picked[0], picked[1]);
        string Value(MetricDelta m, double? v) => v is double d ? $"{d.ToString(m.Unit == "ms" ? "0.00" : "0.#", CultureInfo.CurrentCulture)} {m.Unit}" : "—";
        Comparison = c.Metrics.Select(m => new MetricRow(
            m.Name, Value(m, m.Before), Value(m, m.After),
            m.DeltaPercent is double p ? $"{p.ToString("+0.0;-0.0", CultureInfo.CurrentCulture)}%" : "—",
            m.Verdict switch { DeltaVerdict.Better => SessionFmt.Ok, DeltaVerdict.Worse => SessionFmt.Warn, DeltaVerdict.Informational => SessionFmt.Text, _ => SessionFmt.Muted })).ToList();

        var notes = new List<string>(c.ConditionWarnings);
        if (c.OptimizationsAdded.Count > 0) notes.Insert(0, L.F("Applied between the two sessions: {0}.", string.Join(", ", c.OptimizationsAdded)));
        if (c.OptimizationsRemoved.Count > 0) notes.Insert(0, L.F("Removed between the two sessions: {0}.", string.Join(", ", c.OptimizationsRemoved)));
        ComparisonWarnings = notes;
        ComparisonSummary = $"{c.Before.GameName}, {c.Before.StartedUtc.ToLocalTime():g} → {c.After.StartedUtc.ToLocalTime():g}. {c.Summary} " +
                            L.F("Changes under {0:0}% are treated as normal run-to-run variation.", SessionComparer.NoiseThresholdPercent);
    }

    private void Delete()
    {
        if (Selected is not { } row) return;
        var ok = MessageBox.Show(Application.Current.MainWindow,
            L.F("Delete the {0} session of {1} and its samples? This cannot be undone.", row.Game, row.Started),
            L.T("Delete session"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        if (!ok) return;
        _s.Sessions.Delete(row.Session.Id);
        _s.Log(L.F("Deleted session {0} ({1}).", row.Session.Id, row.Game));
        _ = LoadAsync();
    }
}
