using System.Globalization;
using System.Windows.Media;
using System.Windows.Threading;
using Aquitera.GameBooster.Core.Localization;
using Aquitera.GameBooster.Hardware;
using Aquitera.GameBooster.Monitoring;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aquitera.GameBooster.UI.ViewModels;

public abstract class PageViewModel : ObservableObject
{
    private bool _isBusy;

    public abstract string Title { get; }

    /// <summary>Segoe MDL2 Assets glyph.</summary>
    public abstract string Glyph { get; }

    public bool IsBusy { get => _isBusy; set => SetProperty(ref _isBusy, value); }

    public virtual Task ActivateAsync() => Task.CompletedTask;
    public virtual void Deactivate() { }
}

public sealed record KeyValueRow(string Label, string Value);

public sealed record FindingRow(string Title, string SeverityText, Brush SeverityBrush, IReadOnlyList<string> Facts, string Recommendation, string ConfidenceText, string HowToVerify);
public sealed record InfoSection(string Title, IReadOnlyList<KeyValueRow> Rows);

public static class FindingRows
{
    private static readonly Brush Warn = Frozen("#F5A524"), Accent = Frozen("#2F7BFF"), Muted = Frozen("#8A93A6");

    public static FindingRow From(Diagnostics.Finding f) => new(
        f.Title,
        f.Severity switch
        {
            Diagnostics.FindingSeverity.Warning => L.T("Warning"),
            Diagnostics.FindingSeverity.Suggestion => L.T("Suggestion"),
            _ => L.T("Info"),
        },
        f.Severity switch
        {
            Diagnostics.FindingSeverity.Warning => Warn,
            Diagnostics.FindingSeverity.Suggestion => Accent,
            _ => Muted,
        },
        f.MeasuredFacts,
        f.Recommendation,
        f.Confidence switch
        {
            Diagnostics.Confidence.High => L.T("Confidence: High"),
            Diagnostics.Confidence.Medium => L.T("Confidence: Medium"),
            _ => L.T("Confidence: Low"),
        },
        L.F("How to check: {0}", f.HowToVerify));

    private static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

public static class Fmt
{
    public static string Bytes(long bytes)
    {
        string[] units = [L.T("B"), L.T("KB"), L.T("MB"), L.T("GB"), L.T("TB")];
        double v = bytes;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return string.Create(CultureInfo.CurrentCulture, $"{v:0.#} {units[u]}");
    }
}

public sealed class MainViewModel : ObservableObject
{
    private readonly AppServices _s;
    private PageViewModel _current;

    public MainViewModel(AppServices services)
    {
        _s = services;
        var optimizations = new OptimizationPageViewModel(services);
        Updates = new UpdateViewModel(services);
        Pages =
        [
            new DashboardViewModel(services),
            new HardwareViewModel(services),
            optimizations,
            new GameAudioViewModel(services, optimizations),
            new GamesViewModel(services),
            new SessionsViewModel(services),
            new HistoryViewModel(services),
            new SettingsViewModel(services, Updates),
        ];
        _current = Pages[0];
        _s.Activity.CollectionChanged += (_, _) => OnPropertyChanged(nameof(LatestActivity));
        _ = ActivateSafelyAsync(_current);
    }

    public IReadOnlyList<PageViewModel> Pages { get; }

    public UpdateViewModel Updates { get; }

    public PageViewModel Current
    {
        get => _current;
        set
        {
            if (value is null || ReferenceEquals(value, _current)) return;
            _current.Deactivate();
            _current = value;
            OnPropertyChanged();
            _ = ActivateSafelyAsync(value);
        }
    }

    public string LatestActivity => _s.Activity.FirstOrDefault() ?? L.T("Ready.");

    public string VersionText => L.F("v{0} preview", _s.AppVersion);

    public string ElevationText => _s.IsElevated
        ? L.T("Running as administrator.")
        : L.T("Standard user. Optimizations that need administrator rights are locked.");

    public bool IsElevated => _s.IsElevated;

    public bool CanRestartAsAdmin => !_s.IsElevated;

    public IRelayCommand RestartAsAdminCommand => _restartAsAdmin ??= new RelayCommand(RestartAsAdmin);
    private IRelayCommand? _restartAsAdmin;

    private void RestartAsAdmin()
    {
        if (Environment.ProcessPath is not { } exe) return;
        var args = Security.ElevatedRelaunch.StripInternal(Environment.GetCommandLineArgs().Skip(1).ToList());
        var outcome = Security.ElevatedRelaunch.Start(exe, args, out var message);
        _s.Logger.Info($"Restart as administrator: {outcome} - {message}");
        _s.Log(message);
        // The elevated copy waits for this process to exit (and save any session in progress) before it opens the database.
        if (outcome == Security.RelaunchOutcome.Started) System.Windows.Application.Current.Shutdown();
    }

    private async Task ActivateSafelyAsync(PageViewModel page)
    {
        try { await page.ActivateAsync(); }
        catch (Exception ex)
        {
            _s.Logger.Error($"Page {page.Title} failed to load", ex);
            _s.Log(L.F("{0}: failed to load ({1})", page.Title, ex.Message));
        }
    }
}

public sealed class DashboardViewModel : PageViewModel
{
    private const int HistoryLength = 60;
    private readonly AppServices _s;
    private readonly DispatcherTimer _timer;
    private readonly Queue<double> _cpuHistory = new();
    private bool _sampling;
    private int _samples;

    private double _cpuPercent, _gpuPercent, _ramPercent;
    private string _cpuText = L.T("measuring…"), _gpuText = L.T("measuring…"), _ramText = "…", _commitText = "…";
    private PointCollection _cpuPoints = [];
    private IReadOnlyList<double> _perCore = [];
    private IReadOnlyList<KeyValueRow> _summary = [];

    public DashboardViewModel(AppServices s)
    {
        _s = s;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public override string Title => L.T("Dashboard");
    public override string Glyph => "\uE80F";

    public double CpuPercent { get => _cpuPercent; private set => SetProperty(ref _cpuPercent, value); }
    public double GpuPercent { get => _gpuPercent; private set => SetProperty(ref _gpuPercent, value); }
    public double RamPercent { get => _ramPercent; private set => SetProperty(ref _ramPercent, value); }
    public string CpuText { get => _cpuText; private set => SetProperty(ref _cpuText, value); }
    public string GpuText { get => _gpuText; private set => SetProperty(ref _gpuText, value); }
    public string RamText { get => _ramText; private set => SetProperty(ref _ramText, value); }
    public string CommitText { get => _commitText; private set => SetProperty(ref _commitText, value); }
    private string _vramText = "VRAM: …";
    public string VramText { get => _vramText; private set => SetProperty(ref _vramText, value); }
    public PointCollection CpuPoints { get => _cpuPoints; private set => SetProperty(ref _cpuPoints, value); }
    public IReadOnlyList<double> PerCore { get => _perCore; private set => SetProperty(ref _perCore, value); }
    public IReadOnlyList<KeyValueRow> Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    private IReadOnlyList<FindingRow> _findings = [];
    private string _findingsStatus = L.T("Analysing this PC…");
    public IReadOnlyList<FindingRow> Findings { get => _findings; private set => SetProperty(ref _findings, value); }
    public string FindingsStatus { get => _findingsStatus; private set => SetProperty(ref _findingsStatus, value); }

    public override async Task ActivateAsync()
    {
        _timer.Start(); // sampling only while the dashboard is visible: near-zero CPU otherwise
        await TickAsync();
        if (Summary.Count == 0)
        {
            await LoadSummaryAsync();
            await LoadFindingsAsync();
        }
    }

    private async Task LoadFindingsAsync()
    {
        var hw = await _s.GetHardwareAsync();
        var games = await _s.GetGamesAsync();
        var findings = await Task.Run(() => Diagnostics.FindingsEngine.Analyze(new Diagnostics.DiagnosticsInput(
            hw, games.Games, Diagnostics.FindingsEngine.ReadFixedDrives(), Environment.SystemDirectory[0])));

        Findings = findings.Select(FindingRows.From).ToList();
        FindingsStatus = Findings.Count == 0
            ? L.T("No issues found by the current rules (memory speed and channels, free space, game storage).")
            : L.F("{0} finding(s). Facts below were measured on this PC; recommendations are advice.", Findings.Count);
        foreach (var f in findings) _s.Logger.Info($"Finding {f.Id}: {string.Join(" | ", f.MeasuredFacts)}");
    }

    public override void Deactivate() => _timer.Stop();

    private async Task TickAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var sample = await Task.Run(_s.Monitor.Sample);
            _samples++;
            Apply(sample);
        }
        catch (Exception ex)
        {
            _s.Logger.Error("Monitoring sample failed", ex);
            CpuText = L.T("error");
        }
        finally { _sampling = false; }
    }

    private void Apply(SystemSample s)
    {
        var pending = _samples < 2 ? L.T("measuring…") : L.T("unavailable");
        CpuPercent = s.CpuPercent ?? 0;
        CpuText = s.CpuPercent is double c ? $"{c:0}%" : pending;
        GpuPercent = s.GpuPercent ?? 0;
        GpuText = s.GpuPercent is double g ? $"{g:0}%" : pending;
        RamPercent = s.MemoryLoadPercent;
        RamText = $"{Fmt.Bytes(s.MemoryUsedBytes)} / {Fmt.Bytes(s.MemoryTotalBytes)}";
        CommitText = L.F("Committed memory: {0} of {1} limit (RAM + page file)", Fmt.Bytes(s.CommitUsedBytes), Fmt.Bytes(s.CommitLimitBytes));
        PerCore = s.PerCoreCpuPercent;
        var vramTotal = _s.GetHardwareAsync() is { IsCompletedSuccessfully: true } hw
            ? hw.Result.Gpus.Where(g => g.MemoryIsExact).Select(g => g.DedicatedMemoryBytes).Max() : null;
        VramText = s.VramUsedBytes is long vramUsed
            ? vramTotal is long t ? L.F("VRAM in use: {0} of {1}", Fmt.Bytes(vramUsed), Fmt.Bytes(t)) : L.F("VRAM in use: {0}", Fmt.Bytes(vramUsed))
            : L.F("VRAM in use: {0}", pending);

        if (s.CpuPercent is double cpu)
        {
            _cpuHistory.Enqueue(cpu);
            while (_cpuHistory.Count > HistoryLength) _cpuHistory.Dequeue();
            var points = new PointCollection();
            var i = 0;
            foreach (var v in _cpuHistory)
                points.Add(new System.Windows.Point(i++ * 300.0 / (HistoryLength - 1), 100 - v));
            points.Freeze();
            CpuPoints = points;
        }
    }

    private async Task LoadSummaryAsync()
    {
        var hw = await _s.GetHardwareAsync();
        var rows = new List<KeyValueRow>();
        if (hw.Cpu is { } cpu) rows.Add(new(L.T("Processor"), L.F("{0} · {1} cores / {2} threads", cpu.Name, cpu.PhysicalCores, cpu.LogicalProcessors)));
        foreach (var gpu in hw.Gpus) rows.Add(new(L.T("Graphics card"), gpu.Name));
        if (hw.Memory is { } mem)
        {
            var speed = mem.Modules.Select(m => m.RunningSpeedMts).FirstOrDefault(v => v is > 0);
            rows.Add(new(L.T("Memory"), Fmt.Bytes(mem.TotalBytes)
                + (speed is int sp ? " · " + L.F("running at {0} MT/s", sp) : "")
                + " · " + L.F("{0} module(s)", mem.Modules.Count)));
        }
        foreach (var d in hw.Disks) rows.Add(new(L.T("Storage"), $"{d.Name} · {d.BusType} {d.MediaType.Display()} · {Fmt.Bytes(d.SizeBytes)}"));
        if (hw.Os is { } os) rows.Add(new("Windows", L.F("{0} (build {1})", os.Caption, os.Build)));
        Summary = rows;
    }
}

public sealed class HardwareViewModel : PageViewModel
{
    private readonly AppServices _s;
    private IReadOnlyList<InfoSection> _sections = [];
    private IReadOnlyList<string> _warnings = [];
    private string _status = "";

    public HardwareViewModel(AppServices s)
    {
        _s = s;
        RefreshCommand = new AsyncRelayCommand(() => LoadAsync(refresh: true));
    }

    public override string Title => L.T("My Hardware");
    public override string Glyph => "\uE950";

    public IAsyncRelayCommand RefreshCommand { get; }
    public IReadOnlyList<InfoSection> Sections { get => _sections; private set => SetProperty(ref _sections, value); }
    public IReadOnlyList<string> Warnings { get => _warnings; private set => SetProperty(ref _warnings, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    public override Task ActivateAsync() => Sections.Count == 0 ? LoadAsync(refresh: false) : Task.CompletedTask;

    private async Task LoadAsync(bool refresh)
    {
        IsBusy = true;
        Status = L.T("Detecting hardware…");
        try
        {
            var hw = await _s.GetHardwareAsync(refresh);
            Sections = Build(hw);
            Warnings = hw.Warnings;
            Status = L.F("Detected {0:T}", hw.CollectedUtc.ToLocalTime());
        }
        finally { IsBusy = false; }
    }

    private static List<InfoSection> Build(HardwareSnapshot hw)
    {
        var sections = new List<InfoSection>();
        if (hw.Cpu is { } c)
        {
            sections.Add(new(L.T("Processor"),
            [
                new(L.T("Model"), c.Name),
                new(L.T("Manufacturer"), c.Manufacturer),
                new(L.T("Architecture"), c.Architecture),
                new(L.T("Cores / threads"), $"{c.PhysicalCores} / {c.LogicalProcessors}"),
                new(L.T("Rated max clock"), c.MaxClockMhz is int mhz ? L.F("{0} MHz (from WMI; not the live boost clock)", mhz) : L.T("unknown")),
                new(L.T("Cache"), $"L2 {(c.L2CacheKb is int l2 ? Fmt.Bytes(l2 * 1024L) : "?")} · L3 {(c.L3CacheKb is int l3 ? Fmt.Bytes(l3 * 1024L) : "?")}"),
                new(L.T("Instruction sets"), c.InstructionSets.Count > 0 ? string.Join(", ", c.InstructionSets) : L.T("none detected")),
            ]));
        }
        foreach (var g in hw.Gpus)
        {
            var vram = g.DedicatedMemoryBytes is long b
                ? g.MemoryIsExact ? Fmt.Bytes(b) : L.F("{0} (approximate: WMI caps this value at 4 GB)", Fmt.Bytes(b))
                : L.T("unknown");
            sections.Add(new(L.F("Graphics · {0}", g.Vendor),
            [
                new(L.T("Model"), g.Name),
                new(L.T("Dedicated memory"), vram),
                new(L.T("Driver"), $"{g.DriverVersion ?? "?"}{(g.DriverDate is DateTime d ? $" ({d:d})" : "")}"),
                new(L.T("Display mode"), g.ResolutionX is int x && g.ResolutionY is int y ? $"{x} × {y} @ {g.RefreshRateHz} Hz" : L.T("no display attached")),
            ]));
        }
        if (hw.Memory is { } m)
        {
            var rows = new List<KeyValueRow> { new(L.T("Total"), Fmt.Bytes(m.TotalBytes)) };
            rows.AddRange(m.Modules.Select(mod =>
            {
                var running = mod.RunningSpeedMts?.ToString(CultureInfo.CurrentCulture) ?? "?";
                var rated = mod.RatedSpeedFromPartNumber is int r
                    ? " · " + (r > (mod.RunningSpeedMts ?? 0) + 100
                        ? L.F("rated {0} MT/s per part number: XMP/DOCP/EXPO appears to be off", r)
                        : L.F("rated {0} MT/s per part number", r))
                    : "";
                var vendor = mod.Manufacturer is { Length: > 0 } v && !v.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? $"{v} " : "";
                return new KeyValueRow(mod.Slot, $"{Fmt.Bytes(mod.CapacityBytes)} · {L.F("running at {0} MT/s", running)}{rated} · {vendor}{mod.PartNumber}");
            }));
            sections.Add(new(L.T("Memory"), rows));
        }
        if (hw.Board is { } bd)
        {
            sections.Add(new(L.T("Motherboard & BIOS"),
            [
                new(L.T("Motherboard"), $"{bd.Manufacturer} {bd.Product}"),
                new("BIOS", $"{bd.BiosVendor} {bd.BiosVersion}{(bd.BiosDate is DateTime d ? $" ({d:d})" : "")}"),
            ]));
        }
        if (hw.Disks.Count > 0)
        {
            sections.Add(new(L.T("Storage"), hw.Disks.Select(d => new KeyValueRow(
                d.DriveLetters.Count > 0 ? string.Join(" ", d.DriveLetters.Select(l => $"{l}:")) : L.F("Disk {0}", d.DeviceNumber),
                $"{d.Name} · {d.BusType} {d.MediaType.Display()} · {Fmt.Bytes(d.SizeBytes)} · {L.F("Health: {0}", d.Health)}")).ToList()));
        }
        if (hw.Os is { } os)
            sections.Add(new(L.T("Operating system"), [new("Windows", os.Caption), new(L.T("Version"), L.F("{0} (build {1})", os.Version, os.Build))]));
        return sections;
    }
}
