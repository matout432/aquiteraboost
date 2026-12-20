using Aquitera.GameBooster.Core.Localization;
using System.Windows;
using Aquitera.GameBooster.Security;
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
            MessageBox.Show(L.F("An unexpected error occurred:\n{0}\n\nDetails were written to the log.", args.Exception.Message),
                "Aquitera", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        // An elevated copy started by "Start as administrator" waits until this process's predecessor has exited.
        ElevatedRelaunch.WaitForParentExit(e.Args, TimeSpan.FromSeconds(15));

        try
        {
            // --lang en|fr overrides the saved language for this run only (used by the UI snapshot tests).
            var langIndex = Array.IndexOf(e.Args, "--lang");
            _services = AppServices.Create(langIndex >= 0 && langIndex + 1 < e.Args.Length ? e.Args[langIndex + 1] : null);
        }
        catch (Exception ex)
        {
            MessageBox.Show(L.F("Aquitera could not start:\n{0}", ex.Message), "Aquitera", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        // "Start as administrator" (on by default): ask Windows (UAC) for an elevated copy, then close this one.
        // If the prompt is declined, carry on as a standard user.
        string? elevationNotice = null;
        if (ElevatedRelaunch.ShouldRelaunch(_services.IsElevated, _services.StartAsAdmin, e.Args) && Environment.ProcessPath is { } exe)
        {
            var outcome = ElevatedRelaunch.Start(exe, e.Args, out var message);
            _services.Logger.Info($"Elevation at startup: {outcome} - {message}");
            if (outcome == RelaunchOutcome.Started)
            {
                Shutdown(0);
                return;
            }
            elevationNotice = message;
        }
        var otherAccount = _services.IsElevated && ElevatedRelaunch.IsDifferentAccount(e.Args, ElevatedRelaunch.CurrentUserSid());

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
            L.F("Session saved: {0}, {1} min", s.GameName, Math.Round(s.Duration?.TotalMinutes ?? 0)) +
            (s.Summary?.Frames is { } f ? L.F(", {0:0} FPS average.", f.AverageFps) : L.T(", FPS not captured.")));

        var viewModel = new MainViewModel(_services);
        var window = new MainWindow { DataContext = viewModel };
        MainWindow = window;
        window.Show();
        if (snapshotFolder is not null) _ = UiSnapshot.RunAsync(window, viewModel, snapshotFolder);
        else _ = viewModel.Updates.StartupCheckAsync(); // the snapshot run stays offline and deterministic

        if (elevationNotice is not null) _services.Log(elevationNotice);
        if (otherAccount)
        {
            _services.Logger.Warn("Elevated copy runs under a different account than the one that started it.");
            MessageBox.Show(window,
                L.F("Aquitera is running as {0}, the administrator account entered in the Windows prompt, not as the account that started it.", Environment.UserName) + "\n\n" +
                L.T("Optimizations, settings and gaming sessions will apply to that administrator account, not to yours.") + " " +
                L.T("To optimize your own account, close Aquitera and either sign in with an administrator account or turn off \"Start as administrator\" in Settings."),
                L.T("Different account"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        foreach (var r in recovered) _services.Log(L.F("Recovered interrupted change {0}: {1}", r.OptimizationId, r.Message));
        foreach (var f in corrupt) _services.Log(L.F("WARNING: backup file failed its integrity check and was ignored: {0}", Path.GetFileName(f)));

        if (recovered.Count > 0)
        {
            MessageBox.Show(window,
                L.F("Aquitera was interrupted while applying {0} optimization(s). The original settings were restored.", recovered.Count) + "\n\n" +
                string.Join("\n", recovered.Select(r => $"• {r.OptimizationId}: {r.Message}")),
                L.T("Recovery"), MessageBoxButton.OK, recovered.All(r => r.Success) ? MessageBoxImage.Information : MessageBoxImage.Warning);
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
