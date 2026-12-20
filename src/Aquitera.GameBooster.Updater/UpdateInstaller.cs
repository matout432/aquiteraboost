using System.Diagnostics;

namespace Aquitera.GameBooster.Updater;

public static class UpdateInstaller
{
    /// <summary>
    /// Starts the verified MSI with its normal interface (the user sees the dialogs and the UAC prompt).
    /// The caller should then close the app so its files can be replaced. Settings, history and backups
    /// live in %LOCALAPPDATA% and are kept by the upgrade.
    /// </summary>
    public static void Launch(string msiPath, string logPath)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) { UseShellExecute = false };
        psi.ArgumentList.Add("/i");
        psi.ArgumentList.Add(msiPath);
        psi.ArgumentList.Add("/l*v");
        psi.ArgumentList.Add(logPath);
        Process.Start(psi)?.Dispose();
    }
}
