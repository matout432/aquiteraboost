using Aquitera.GameBooster.Core.Localization;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace Aquitera.GameBooster.Security;

public enum RelaunchOutcome { Started, Declined, Failed }

/// <summary>
/// Starts the app again with administrator rights through the normal Windows UAC prompt ("runas").
/// It never bypasses UAC: the user approves or declines, and a declined prompt leaves the app running as a standard user.
/// </summary>
public static class ElevatedRelaunch
{
    /// <summary>Added to the elevated copy so it never asks again, even if Windows started it without elevation.</summary>
    public const string AttemptedFlag = "--elevation-attempted";

    /// <summary>The elevated copy waits for the original process to exit before opening the database.</summary>
    public const string WaitForPidFlag = "--wait-for-pid";

    /// <summary>SID of the account that asked for elevation, to detect "another administrator account was used".</summary>
    public const string LaunchedByFlag = "--launched-by";

    private const int ErrorCancelled = 1223; // ERROR_CANCELLED: the user chose "No" in the UAC prompt

    public static bool ShouldRelaunch(bool isElevated, bool settingEnabled, IReadOnlyList<string> args) =>
        !isElevated && settingEnabled && !args.Contains(AttemptedFlag) && !args.Contains("--ui-snapshot");

    /// <summary>Original arguments minus the internal flags, plus the flags for the elevated copy.</summary>
    public static List<string> BuildArguments(IReadOnlyList<string> args, int currentPid, string? userSid)
    {
        var result = StripInternal(args);
        result.Add(AttemptedFlag);
        result.Add(WaitForPidFlag);
        result.Add(currentPid.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(userSid))
        {
            result.Add(LaunchedByFlag);
            result.Add(userSid);
        }
        return result;
    }

    public static List<string> StripInternal(IReadOnlyList<string> args)
    {
        var result = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == AttemptedFlag) continue;
            if (args[i] is WaitForPidFlag or LaunchedByFlag) { i++; continue; }
            result.Add(args[i]);
        }
        return result;
    }

    public static string? GetValue(IReadOnlyList<string> args, string flag)
    {
        for (var i = 0; i < args.Count - 1; i++)
            if (args[i] == flag) return args[i + 1];
        return null;
    }

    public static string? CurrentUserSid()
    {
        using var id = WindowsIdentity.GetCurrent();
        return id.User?.Value;
    }

    /// <summary>
    /// True when the elevated copy runs under a different account than the one that started it
    /// (a standard user typed an administrator's credentials). HKCU and %LOCALAPPDATA% are then that account's.
    /// </summary>
    public static bool IsDifferentAccount(IReadOnlyList<string> args, string? currentSid) =>
        GetValue(args, LaunchedByFlag) is { } launchedBy && currentSid is not null &&
        !string.Equals(launchedBy, currentSid, StringComparison.OrdinalIgnoreCase);

    /// <summary>Shows the UAC prompt and starts the elevated copy. Does not exit the current process.</summary>
    public static RelaunchOutcome Start(string exePath, IReadOnlyList<string> args, out string message)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = true, // required for the "runas" verb (UAC prompt)
            Verb = "runas",
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory,
        };
        foreach (var a in BuildArguments(args, Environment.ProcessId, CurrentUserSid())) psi.ArgumentList.Add(a);
        try
        {
            Process.Start(psi)?.Dispose();
            message = L.T("Restarting with administrator rights.");
            return RelaunchOutcome.Started;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            message = L.T("Administrator rights were declined in the Windows prompt; running as a standard user.");
            return RelaunchOutcome.Declined;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            message = L.F("Could not restart with administrator rights ({0}); running as a standard user.", ex.Message);
            return RelaunchOutcome.Failed;
        }
    }

    /// <summary>
    /// Restarts the app at the same privilege level (used after a language change). An elevated process starts an elevated copy
    /// without a new prompt; a standard one is not asked again (the attempted flag is set).
    /// </summary>
    public static bool RestartSameLevel(string exePath, IReadOnlyList<string> args, out string message)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory,
        };
        foreach (var a in BuildArguments(args, Environment.ProcessId, CurrentUserSid())) psi.ArgumentList.Add(a);
        try
        {
            Process.Start(psi)?.Dispose();
            message = L.T("Restarting.");
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            message = ex.Message;
            return false;
        }
    }

    /// <summary>Waits (bounded) for the process that started this one to exit, so two copies never share the database.</summary>
    public static void WaitForParentExit(IReadOnlyList<string> args, TimeSpan timeout)
    {
        if (!int.TryParse(GetValue(args, WaitForPidFlag), out var pid) || pid == Environment.ProcessId) return;
        try
        {
            using var p = Process.GetProcessById(pid);
            p.WaitForExit((int)timeout.TotalMilliseconds);
        }
        catch (ArgumentException) { } // already gone
        catch (InvalidOperationException) { }
    }
}
