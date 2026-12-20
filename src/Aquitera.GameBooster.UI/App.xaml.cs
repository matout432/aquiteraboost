using System.Windows;
using Aquitera.GameBooster.UI.ViewModels;

namespace Aquitera.GameBooster.UI;

public partial class App : Application
{
    private AppServices? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var snapshotFolder = UiSnapshot.GetFolder(e.Args);
        if (snapshotFolder is not null) UiSnapshot.InstallBindingErrorLog(snapshotFolder);

        DispatcherUnhandledException += (_, args) =>
        {
            _services?.Logger.Error("Unhandled UI exception", args.Exception);
            MessageBox.Show($"An unexpected error occurred:\n{args.Exception.Message}\n\nDetails were written to the log.",
                "Aquitera", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        try
        {
            _services = AppServices.Create();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Aquitera could not start:\n{ex.Message}", "Aquitera", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // Crash safety: undo any optimization that was interrupted mid-apply in a previous run.
        var recovered = _services.Executor.RecoverInterrupted();
        var corrupt = _services.Journals.LoadAll().CorruptFiles;

        // Game detection needs the library; the recorder starts watching once the first scan is done.
        var services = _services;
        _ = services.GetGamesAsync().ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && services.AutoRecord) services.Recorder.Start();
        }, TaskScheduler.Default);
        services.Recorder.SessionCompleted += s => services.Log(
            $"Session saved: {s.GameName}, {Math.Round(s.Duration?.TotalMinutes ?? 0)} min" +
            (s.Summary?.Frames is { } f ? $", {f.AverageFps:0} FPS average." : ", FPS not captured."));

        var viewModel = new MainViewModel(_services);
        var window = new MainWindow { DataContext = viewModel };
        MainWindow = window;
        window.Show();
        if (snapshotFolder is not null) _ = UiSnapshot.RunAsync(window, viewModel, snapshotFolder);
        else _ = viewModel.Updates.StartupCheckAsync(); // the snapshot run stays offline and deterministic

        foreach (var r in recovered) _services.Log($"Recovered interrupted change {r.OptimizationId}: {r.Message}");
        foreach (var f in corrupt) _services.Log($"WARNING: backup file failed its integrity check and was ignored: {Path.GetFileName(f)}");

        if (recovered.Count > 0)
        {
            MessageBox.Show(window,
                $"Aquitera was interrupted while applying {recovered.Count} optimization(s). The original settings were restored.\n\n" +
                string.Join("\n", recovered.Select(r => $"• {r.OptimizationId}: {r.Message}")),
                "Recovery", MessageBoxButton.OK, recovered.All(r => r.Success) ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Saves a session in progress and stops PresentMon's ETW session cleanly.
        try { _services?.Recorder.Dispose(); }
        catch (Exception ex) { _services?.Logger.Error("Recorder shutdown failed", ex); }
        base.OnExit(e);
    }
}
