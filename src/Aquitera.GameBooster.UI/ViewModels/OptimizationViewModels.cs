using Aquitera.GameBooster.Core.Localization;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Aquitera.GameBooster.Backup;
using Aquitera.GameBooster.Core.Optimization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Aquitera.GameBooster.UI.ViewModels;

public sealed record ChangeRow(string Target, string Current, string TargetValue);

/// <summary>Mode filter: <see cref="Code"/> is the internal name, <see cref="Label"/> what the list shows.</summary>
public sealed record ModeOption(string Code, string Label)
{
    public override string ToString() => Label;
}

public static class OptimizationText
{
    public static string Risk(RiskLevel r) => r switch
    {
        RiskLevel.Safe => L.T("Safe"),
        RiskLevel.Low => L.T("Low"),
        RiskLevel.Medium => L.T("Medium"),
        _ => L.T("High"),
    };

    public static string Category(OptimizationCategory c) => L.T(c.ToString());

    public static string Mode(string code) => code == "All" ? L.T("All") : L.T(code + " mode");
}

public sealed class OptimizationItemViewModel : ObservableObject
{
    private static readonly Brush Ok = Frozen("#34D399"), Warn = Frozen("#F5A524"), Muted = Frozen("#8A93A6");
    private readonly OptimizationPageViewModel _page;
    private OptimizationState _state;
    private string _stateText = "", _stateDetail = "";
    private Brush _stateBrush = Muted;
    private string? _journalId;
    private IReadOnlyList<ChangeRow> _changes = [];

    public OptimizationItemViewModel(OptimizationDefinition definition, OptimizationPageViewModel page)
    {
        Definition = definition;
        _page = page;
        ApplyCommand = new AsyncRelayCommand(() => _page.ApplyAsync(this), () => CanApply);
        RestoreCommand = new AsyncRelayCommand(() => _page.RestoreAsync(this), () => CanRestore);
    }

    public OptimizationDefinition Definition { get; }
    public string Title => Definition.Title;
    public string Description => Definition.Description;
    public string Explanation => Definition.Explanation;
    public string EstimatedImpact => Definition.EstimatedImpact;
    public string Compatibility => Definition.Compatibility;
    public string Category => OptimizationText.Category(Definition.Category);
    public string RiskText => L.F("Risk: {0}", OptimizationText.Risk(Definition.Risk));
    public bool RequiresAdmin => Definition.RequiresAdmin;
    public bool RequiresRestart => Definition.RequiresRestart;

    public OptimizationState State { get => _state; private set => SetProperty(ref _state, value); }
    public string StateText { get => _stateText; private set => SetProperty(ref _stateText, value); }
    public string StateDetail { get => _stateDetail; private set => SetProperty(ref _stateDetail, value); }
    public Brush StateBrush { get => _stateBrush; private set => SetProperty(ref _stateBrush, value); }
    public IReadOnlyList<ChangeRow> Changes { get => _changes; private set => SetProperty(ref _changes, value); }
    public string? RestorableJournalId { get => _journalId; private set => SetProperty(ref _journalId, value); }

    private string _measuredEffect = "";
    /// <summary>Result measured from recorded sessions, never derived from the estimate.</summary>
    public string MeasuredEffect { get => _measuredEffect; private set => SetProperty(ref _measuredEffect, value); }

    public void SetMeasuredEffect(IReadOnlyList<Benchmark.MeasuredEffect> effects)
    {
        if (Definition.Category is OptimizationCategory.Audio or OptimizationCategory.Input)
        {
            MeasuredEffect = L.T("Not measurable with FPS: this setting changes how the PC behaves (sound, input), not frame rate.");
            return;
        }
        if (effects.Count == 0)
        {
            MeasuredEffect = L.T("Not measured yet. Play a game once before and once after applying this (same scene, same length, PresentMon installed) and Aquitera will compare the sessions.");
            return;
        }
        MeasuredEffect = string.Join("\n", effects.Select(e =>
        {
            var c = e.Comparison;
            var caveats = c.ConditionWarnings.Count - 1; // the last warning (same scene) always applies
            return $"{e.GameName} ({c.Before.StartedUtc.ToLocalTime():d} → {c.After.StartedUtc.ToLocalTime():d}): {c.Summary}" +
                   (e.IsolatedChange ? "" : " " + L.T("Other settings also changed between these sessions, so this is not attributable to this optimization alone.")) +
                   (caveats > 0 ? " " + L.F("{0} comparability warning(s): see Sessions & FPS.", caveats) : "");
        }));
    }

    public bool CanApply => !_page.IsBusy
                            && (State == OptimizationState.NotApplied || State == OptimizationState.Partial)
                            && (!RequiresAdmin || _page.IsElevated);

    public bool CanRestore => !_page.IsBusy && RestorableJournalId is not null;

    public IAsyncRelayCommand ApplyCommand { get; }
    public IAsyncRelayCommand RestoreCommand { get; }

    public void Refresh(TransactionalExecutor executor)
    {
        State = executor.Evaluate(Definition, out var reason);
        RestorableJournalId = executor.GetRestorableJournal(Definition.Id)?.Id;

        StateText = State switch
        {
            OptimizationState.Applied => L.T("Applied"),
            OptimizationState.NotApplied => L.T("Not applied"),
            OptimizationState.Partial => L.T("Partially applied"),
            _ => L.T("Unavailable"),
        };
        StateBrush = State switch
        {
            OptimizationState.Applied => Ok,
            OptimizationState.Partial => Warn,
            _ => Muted,
        };
        StateDetail = State == OptimizationState.Unavailable ? reason ?? ""
            : RestorableJournalId is not null ? L.T("Aquitera backup available")
            : State == OptimizationState.Applied ? L.T("Already set this way before Aquitera")
            : RequiresAdmin && !_page.IsElevated ? L.T("Needs administrator rights")
            : "";

        Changes = Definition.Changes.Select(c =>
        {
            string current;
            try { current = c.IsAvailable(out _) ? c.CurrentValueDisplay() : L.T("n/a"); }
            catch (Exception ex) { current = L.F("unreadable ({0})", ex.Message); }
            return new ChangeRow(c.Target, current, c.TargetValueDisplay);
        }).ToList();

        NotifyCommands();
    }

    public void NotifyCommands()
    {
        ApplyCommand.NotifyCanExecuteChanged();
        RestoreCommand.NotifyCanExecuteChanged();
    }

    private static Brush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

public sealed class OptimizationPageViewModel : PageViewModel
{
    private readonly AppServices _s;
    private ModeOption _selectedMode;

    public OptimizationPageViewModel(AppServices s)
    {
        _s = s;
        Modes = new[] { "All", "Safe", "Balanced", "Advanced" }.Select(code => new ModeOption(code, OptimizationText.Mode(code))).ToList();
        _selectedMode = Modes[0];
        Items = new ObservableCollection<OptimizationItemViewModel>(s.Catalog.Select(d => new OptimizationItemViewModel(d, this)));
        ItemsView = CollectionViewSource.GetDefaultView(Items);
        ItemsView.Filter = o => o is OptimizationItemViewModel item && MatchesMode(item);
        RefreshCommand = new RelayCommand(RefreshAll, () => !IsBusy);
        ApplyModeCommand = new AsyncRelayCommand(ApplyModeAsync, () => !IsBusy && _selectedMode.Code != "All");
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(IsBusy)) return;
            foreach (var i in Items) i.NotifyCommands();
            RefreshCommand.NotifyCanExecuteChanged();
            ApplyModeCommand.NotifyCanExecuteChanged();
        };
    }

    public override string Title => L.T("Windows Optimization");
    public override string Glyph => "\uE945";

    public ObservableCollection<OptimizationItemViewModel> Items { get; }
    public ICollectionView ItemsView { get; }
    public IReadOnlyList<ModeOption> Modes { get; }
    public bool IsElevated => _s.IsElevated;
    public bool ShowElevationWarning => !IsElevated && Items.Any(i => i.RequiresAdmin);
    public IRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand ApplyModeCommand { get; }

    public ModeOption SelectedMode
    {
        get => _selectedMode;
        set
        {
            if (value is null || !SetProperty(ref _selectedMode, value)) return;
            ItemsView.Refresh();
            ApplyModeCommand.NotifyCanExecuteChanged();
        }
    }

    public override Task ActivateAsync()
    {
        RefreshAll();
        return Task.CompletedTask;
    }

    private bool MatchesMode(OptimizationItemViewModel item) =>
        _selectedMode.Code == "All" || (Enum.TryParse<OptimizationMode>(_selectedMode.Code, out var m) && item.Definition.Modes.Contains(m));

    private void RefreshAll()
    {
        IReadOnlyList<Core.Sessions.GamingSession> sessions = [];
        try { sessions = _s.Sessions.GetRecent(500); }
        catch (Exception ex) { _s.Logger.Error("Could not load sessions for measured effects", ex); }

        foreach (var item in Items)
        {
            try
            {
                item.Refresh(_s.Executor);
                item.SetMeasuredEffect(Benchmark.OptimizationEffectAnalyzer.Find(sessions, item.Definition.Id));
            }
            catch (Exception ex) { _s.Logger.Error($"Could not evaluate {item.Definition.Id}", ex); }
        }
    }

    public async Task ApplyAsync(OptimizationItemViewModel item)
    {
        var d = item.Definition;
        var text = $"{d.Title}\n\n" +
                   string.Join("\n", item.Changes.Select(c => $"• {c.Target}\n    {c.Current}  →  {c.TargetValue}")) +
                   "\n\n" + L.F("Risk: {0}", OptimizationText.Risk(d.Risk)) + "\n" + L.F("Estimated impact: {0}", d.EstimatedImpact) +
                   (d.RequiresRestart ? "\n\n" + L.T("A Windows restart is needed for this to take effect.") : "") +
                   "\n\n" + L.T("The current values are backed up first and can be restored at any time.") + "\n\n" + L.T("Apply this change?");
        if (!Confirm(text, L.T("Confirm optimization"))) return;
        await RunAsync(() => _s.Executor.Apply(d), L.F("Apply \"{0}\"", d.Title), restartNotice: d.RequiresRestart);
    }

    public async Task RestoreAsync(OptimizationItemViewModel item)
    {
        if (item.RestorableJournalId is not { } id) return;
        if (!Confirm(L.F("Restore the settings that were in place before \"{0}\" was applied?", item.Title), L.T("Restore original settings"))) return;
        await RunAsync(() => _s.Executor.Restore(id), L.F("Restore \"{0}\"", item.Title), restartNotice: item.RequiresRestart);
    }

    private async Task ApplyModeAsync()
    {
        var candidates = Items.Where(i => MatchesMode(i) && i.CanApply).ToList();
        if (candidates.Count == 0)
        {
            MessageBox.Show(Owner(), L.F("Everything in {0} that can be applied here is already applied.", SelectedMode.Label), "Aquitera", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var text = L.F("{0} will apply {1} optimization(s):", SelectedMode.Label, candidates.Count) + "\n\n" +
                   string.Join("\n", candidates.Select(c => "• " + L.F("{0} (risk: {1})", c.Title, OptimizationText.Risk(c.Definition.Risk)))) +
                   "\n\n" + L.T("Each one is backed up, verified, and can be restored individually.") + "\n\n" + L.T("Continue?");
        if (!Confirm(text, L.F("Apply {0}", SelectedMode.Label))) return;
        foreach (var c in candidates)
            await RunAsync(() => _s.Executor.Apply(c.Definition), L.F("Apply \"{0}\"", c.Title), quietOnSuccess: true);
    }

    private async Task RunAsync(Func<OperationResult> operation, string label, bool quietOnSuccess = false, bool restartNotice = false)
    {
        IsBusy = true;
        try
        {
            var result = await Task.Run(operation);
            _s.Log($"{label}: {result.Message}");
            if (!result.Success)
                MessageBox.Show(Owner(), result.Message, label, MessageBoxButton.OK, MessageBoxImage.Warning);
            else if (!quietOnSuccess && restartNotice)
                MessageBox.Show(Owner(), result.Message, label, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            _s.Logger.Error(label, ex);
            MessageBox.Show(Owner(), ex.Message, label, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            RefreshAll();
        }
    }

    private static Window Owner() => Application.Current.MainWindow;

    private static bool Confirm(string text, string caption) =>
        MessageBox.Show(Owner(), text, caption, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
}
