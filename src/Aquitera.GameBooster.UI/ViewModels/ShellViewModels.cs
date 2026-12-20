using System.Globalization;
using System.Windows.Media;
using System.Windows.Threading;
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
        f.Severity.ToString(),
        f.Severity switch
        {
            Diagnostics.FindingSeverity.Warning => Warn,
            Diagnostics.FindingSeverity.Suggestion => Accent,
            _ => Muted,
        },
        f.MeasuredFacts,
        f.Recommendation,
        $"Confidence: {f.Confidence}",
        $"How to check: {f.HowToVerify}");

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
        string[] units = ["B", "KB", "MB", "GB", "TB"];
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
        Pages =
        [
            new DashboardViewModel(services),
            new HardwareViewModel(services),
            optimizations,
            new GameAudioViewModel(services, optimizations),
            new GamesViewModel(services),
            new SessionsViewModel(services),
            new HistoryViewModel(services),
        ];
        _current = Pages[0];
        Updates = new UpdateViewModel(services);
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

    public string LatestActivity => _s.Activity.FirstOrDefault() ?? "Ready.";

    public string VersionText => $"v{_s.AppVersion} preview";

    public string ElevationText => _s.IsElevated
        ? "Running as administrator."
        : "Standard user. Optimizations that need administrator rights are locked.";

    public bool IsElevated => _s.IsElevated;

    public bool CanRestartAsAdmin => !_s.IsElevated;

    /// <summary>Ask for administrator rights (UAC) every time Aquitera starts.</summary>
    public bool StartAsAdmin
    {
        get => _s.StartAsAdmin;
        set
        {
            _s.StartAsAdmin = value;
            OnPropertyChanged();
            _s.Log(value ? "Aquitera will ask for administrator rights when it starts." : "Aquitera will start as a standard user.");
        }
    }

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
            _s.Log($"{page.Title}: failed to load ({ex.Message})");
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
    private string _cpuText = "measuring…", _gpuText = "measuring…", _ramText = "…", _commitText = "…";
    private PointCollection _cpuPoints = [];
    private IReadOnlyList<double> _perCore = [];
    private IReadOnlyList<KeyValueRow> _summary = [];

    public DashboardViewModel(AppServices s)
    {
        _s = s;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public override string Title => "Dashboard";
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
    private string _findingsStatus = "Analysing this PC…";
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
            ? "No issues found by the current rules (memory speed and channels, free space, game storage)."
            : $"{Findings.Count} finding(s). Facts below were measured on this PC; recommendations are advice.";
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
            CpuText = "error";
        }
        finally { _sampling = false; }
    }

    private void Apply(SystemSample s)
    {
        var pending = _samples < 2 ? "measuring…" : "unavailable";
        CpuPercent = s.CpuPercent ?? 0;
        CpuText = s.CpuPercent is double c ? $"{c:0}%" : pending;
        GpuPercent = s.GpuPercent ?? 0;
        GpuText = s.GpuPercent is double g ? $"{g:0}%" : pending;
        RamPercent = s.MemoryLoadPercent;
        RamText = $"{Fmt.Bytes(s.MemoryUsedBytes)} / {Fmt.Bytes(s.MemoryTotalBytes)}";
        CommitText = $"Committed memory: {Fmt.Bytes(s.CommitUsedBytes)} of {Fmt.Bytes(s.CommitLimitBytes)} limit (RAM + page file)";
        PerCore = s.PerCoreCpuPercent;
        var vramTotal = _s.GetHardwareAsync() is { IsCompletedSuccessfully: true } hw
            ? hw.Result.Gpus.Where(g => g.MemoryIsExact).Select(g => g.DedicatedMemoryBytes).Max() : null;
        VramText = s.VramUsedBytes is long vramUsed
            ? $"VRAM in use: {Fmt.Bytes(vramUsed)}{(vramTotal is long t ? $" of {Fmt.Bytes(t)}" : "")}"
            : $"VRAM in use: {pending}";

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
        if (hw.Cpu is { } cpu) rows.Add(new("Processor", $"{cpu.Name} · {cpu.PhysicalCores} cores / {cpu.LogicalProcessors} threads"));
        foreach (var gpu in hw.Gpus) rows.Add(new("Graphics", gpu.Name));
        if (hw.Memory is { } mem)
        {
            var speed = mem.Modules.Select(m => m.RunningSpeedMts).FirstOrDefault(v => v is > 0);
            rows.Add(new("Memory", $"{Fmt.Bytes(mem.TotalBytes)}{(speed is int sp ? $" · running at {sp} MT/s" : "")} · {mem.Modules.Count} module(s)"));
        }
        foreach (var d in hw.Disks) rows.Add(new("Storage", $"{d.Name} · {d.BusType} {d.MediaType.Display()} · {Fmt.Bytes(d.SizeBytes)}"));
        if (hw.Os is { } os) rows.Add(new("Windows", $"{os.Caption} (build {os.Build})"));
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

    public override string Title => "My Hardware";
    public override string Glyph => "\uE950";

    public IAsyncRelayCommand RefreshCommand { get; }
    public IReadOnlyList<InfoSection> Sections { get => _sections; private set => SetProperty(ref _sections, value); }
    public IReadOnlyList<string> Warnings { get => _warnings; private set => SetProperty(ref _warnings, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    public override Task ActivateAsync() => Sections.Count == 0 ? LoadAsync(refresh: false) : Task.CompletedTask;

    private async Task LoadAsync(bool refresh)
    {
        IsBusy = true;
        Status = "Detecting hardware…";
        try
        {
            var hw = await _s.GetHardwareAsync(refresh);
            Sections = Build(hw);
            Warnings = hw.Warnings;
            Status = $"Detected {hw.CollectedUtc.ToLocalTime():T}";
        }
        finally { IsBusy = false; }
    }

    private static List<InfoSection> Build(HardwareSnapshot hw)
    {
        var sections = new List<InfoSection>();
        if (hw.Cpu is { } c)
        {
            sections.Add(new("Processor",
            [
                new("Model", c.Name),
                new("Manufacturer", c.Manufacturer),
                new("Architecture", c.Architecture),
                new("Cores / threads", $"{c.PhysicalCores} / {c.LogicalProcessors}"),
                new("Rated max clock", c.MaxClockMhz is int mhz ? $"{mhz} MHz (from WMI; not the live boost clock)" : "unknown"),
                new("Cache", $"L2 {(c.L2CacheKb is int l2 ? Fmt.Bytes(l2 * 1024L) : "?")} · L3 {(c.L3CacheKb is int l3 ? Fmt.Bytes(l3 * 1024L) : "?")}"),
                new("Instruction sets", c.InstructionSets.Count > 0 ? string.Join(", ", c.InstructionSets) : "none detected"),
            ]));
        }
        foreach (var g in hw.Gpus)
        {
            var vram = g.DedicatedMemoryBytes is long b
                ? g.MemoryIsExact ? Fmt.Bytes(b) : $"{Fmt.Bytes(b)} (approximate: WMI caps this value at 4 GB)"
                : "unknown";
            sections.Add(new($"Graphics · {g.Vendor}",
            [
                new("Model", g.Name),
                new("Dedicated memory", vram),
                new("Driver", $"{g.DriverVersion ?? "?"}{(g.DriverDate is DateTime d ? $" ({d:d})" : "")}"),
                new("Display mode", g.ResolutionX is int x && g.ResolutionY is int y ? $"{x} × {y} @ {g.RefreshRateHz} Hz" : "no display attached"),
            ]));
        }
        if (hw.Memory is { } m)
        {
            var rows = new List<KeyValueRow> { new("Total", Fmt.Bytes(m.TotalBytes)) };
            rows.AddRange(m.Modules.Select(mod =>
            {
                var running = mod.RunningSpeedMts?.ToString(CultureInfo.CurrentCulture) ?? "?";
                var rated = mod.RatedSpeedFromPartNumber is int r
                    ? r > (mod.RunningSpeedMts ?? 0) + 100
                        ? $" · rated {r} MT/s per part number: XMP/DOCP/EXPO appears to be off"
                        : $" · rated {r} MT/s per part number"
                    : "";
                var vendor = mod.Manufacturer is { Length: > 0 } v && !v.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? $"{v} " : "";
                return new KeyValueRow(mod.Slot, $"{Fmt.Bytes(mod.CapacityBytes)} · running at {running} MT/s{rated} · {vendor}{mod.PartNumber}");
            }));
            sections.Add(new("Memory", rows));
        }
        if (hw.Board is { } bd)
        {
            sections.Add(new("Motherboard & BIOS",
            [
                new("Motherboard", $"{bd.Manufacturer} {bd.Product}"),
                new("BIOS", $"{bd.BiosVendor} {bd.BiosVersion}{(bd.BiosDate is DateTime d ? $" ({d:d})" : "")}"),
            ]));
        }
        if (hw.Disks.Count > 0)
        {
            sections.Add(new("Storage", hw.Disks.Select(d => new KeyValueRow(
                d.DriveLetters.Count > 0 ? string.Join(" ", d.DriveLetters.Select(l => $"{l}:")) : $"Disk {d.DeviceNumber}",
                $"{d.Name} · {d.BusType} {d.MediaType.Display()} · {Fmt.Bytes(d.SizeBytes)} · Health: {d.Health}")).ToList()));
        }
        if (hw.Os is { } os)
            sections.Add(new("Operating system", [new("Windows", os.Caption), new("Version", $"{os.Version} (build {os.Build})")]));
        return sections;
    }
}
