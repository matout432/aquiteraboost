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
    public string Category => Definition.Category.ToString();
    public string RiskText => $"Risk: {Definition.Risk}";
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
            MeasuredEffect = "Not measurable with FPS: this setting changes how the PC behaves (sound, input), not frame rate.";
            return;
        }
        if (effects.Count == 0)
        {
            MeasuredEffect = "Not measured yet. Play a game once before and once after applying this (same scene, same length, PresentMon installed) and Aquitera will compare the sessions.";
            return;
        }
        MeasuredEffect = string.Join("\n", effects.Select(e =>
        {
            var c = e.Comparison;
            var caveats = c.ConditionWarnings.Count - 1; // the last warning (same scene) always applies
            return $"{e.GameName} ({c.Before.StartedUtc.ToLocalTime():d} → {c.After.StartedUtc.ToLocalTime():d}): {c.Summary}" +
                   (e.IsolatedChange ? "" : " Other settings also changed between these sessions, so this is not attributable to this optimization alone.") +
                   (caveats > 0 ? $" {caveats} comparability warning(s): see Sessions & FPS." : "");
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
            OptimizationState.Applied => "Applied",
            OptimizationState.NotApplied => "Not applied",
            OptimizationState.Partial => "Partially applied",
            _ => "Unavailable",
        };
        StateBrush = State switch
        {
            OptimizationState.Applied => Ok,
            OptimizationState.Partial => Warn,
            _ => Muted,
        };
        StateDetail = State == OptimizationState.Unavailable ? reason ?? ""
            : RestorableJournalId is not null ? "Aquitera backup available"
            : State == OptimizationState.Applied ? "Already set this way before Aquitera"
            : RequiresAdmin && !_page.IsElevated ? "Needs administrator rights"
            : "";

        Changes = Definition.Changes.Select(c =>
        {
            string current;
            try { current = c.IsAvailable(out _) ? c.CurrentValueDisplay() : "n/a"; }
            catch (Exception ex) { current = $"unreadable ({ex.Message})"; }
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
    private string _selectedMode = "All";

    public OptimizationPageViewModel(AppServices s)
    {
        _s = s;
        Items = new ObservableCollection<OptimizationItemViewModel>(s.Catalog.Select(d => new OptimizationItemViewModel(d, this)));
        ItemsView = CollectionViewSource.GetDefaultView(Items);
        ItemsView.Filter = o => o is OptimizationItemViewModel item && MatchesMode(item);
        RefreshCommand = new RelayCommand(RefreshAll, () => !IsBusy);
        ApplyModeCommand = new AsyncRelayCommand(ApplyModeAsync, () => !IsBusy && _selectedMode != "All");
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(IsBusy)) return;
            foreach (var i in Items) i.NotifyCommands();
            RefreshCommand.NotifyCanExecuteChanged();
            ApplyModeCommand.NotifyCanExecuteChanged();
        };
    }

    public override string Title => "Windows Optimization";
    public override string Glyph => "\uE945";

    public ObservableCollection<OptimizationItemViewModel> Items { get; }
    public ICollectionView ItemsView { get; }
    public IReadOnlyList<string> Modes { get; } = ["All", "Safe", "Balanced", "Advanced"];
    public bool IsElevated => _s.IsElevated;
    public bool ShowElevationWarning => !IsElevated && Items.Any(i => i.RequiresAdmin);
    public IRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand ApplyModeCommand { get; }

    public string SelectedMode
    {
        get => _selectedMode;
        set
        {
            if (!SetProperty(ref _selectedMode, value)) return;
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
        _selectedMode == "All" || (Enum.TryParse<OptimizationMode>(_selectedMode, out var m) && item.Definition.Modes.Contains(m));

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
                   $"\n\nRisk: {d.Risk}\nEstimated impact: {d.EstimatedImpact}" +
                   (d.RequiresRestart ? "\n\nA Windows restart is needed for this to take effect." : "") +
                   "\n\nThe current values are backed up first and can be restored at any time.\n\nApply this change?";
        if (!Confirm(text, "Confirm optimization")) return;
        await RunAsync(() => _s.Executor.Apply(d), $"Apply \"{d.Title}\"");
    }

    public async Task RestoreAsync(OptimizationItemViewModel item)
    {
        if (item.RestorableJournalId is not { } id) return;
        if (!Confirm($"Restore the settings that were in place before \"{item.Title}\" was applied?", "Restore original settings")) return;
        await RunAsync(() => _s.Executor.Restore(id), $"Restore \"{item.Title}\"");
    }

    private async Task ApplyModeAsync()
    {
        var candidates = Items.Where(i => MatchesMode(i) && i.CanApply).ToList();
        if (candidates.Count == 0)
        {
            MessageBox.Show(Owner(), $"Everything in {SelectedMode} mode that can be applied here is already applied.", "Aquitera", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var text = $"{SelectedMode} mode will apply {candidates.Count} optimization(s):\n\n" +
                   string.Join("\n", candidates.Select(c => $"• {c.Title} (risk: {c.Definition.Risk})")) +
                   "\n\nEach one is backed up, verified, and can be restored individually.\n\nContinue?";
        if (!Confirm(text, $"Apply {SelectedMode} mode")) return;
        foreach (var c in candidates)
            await RunAsync(() => _s.Executor.Apply(c.Definition), $"Apply \"{c.Title}\"", quietOnSuccess: true);
    }

    private async Task RunAsync(Func<OperationResult> operation, string label, bool quietOnSuccess = false)
    {
        IsBusy = true;
        try
        {
            var result = await Task.Run(operation);
            _s.Log($"{label}: {result.Message}");
            if (!result.Success)
                MessageBox.Show(Owner(), result.Message, label, MessageBoxButton.OK, MessageBoxImage.Warning);
            else if (!quietOnSuccess && result.Message.Contains("Restart", StringComparison.Ordinal))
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
