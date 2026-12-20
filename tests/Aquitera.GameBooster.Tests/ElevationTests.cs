using System.Diagnostics;
using Aquitera.GameBooster.Security;

namespace Aquitera.GameBooster.Tests;

public sealed class ElevationTests
{
    [Theory]
    [InlineData(false, true, new string[0], true)]                                   // standard user, setting on → ask
    [InlineData(true, true, new string[0], false)]                                    // already admin
    [InlineData(false, false, new string[0], false)]                                  // setting off
    [InlineData(false, true, new[] { ElevatedRelaunch.AttemptedFlag }, false)]        // already tried once: never loop
    [InlineData(false, true, new[] { "--ui-snapshot", "C:\\snap" }, false)]           // test runs stay non-elevated
    public void Decides_when_to_ask_for_elevation(bool elevated, bool setting, string[] args, bool expected) =>
        Assert.Equal(expected, ElevatedRelaunch.ShouldRelaunch(elevated, setting, args));

    [Fact]
    public void Builds_arguments_for_the_elevated_copy()
    {
        var args = ElevatedRelaunch.BuildArguments(["--foo", "a b"], 4242, "S-1-5-21-1-2-3-1001");
        Assert.Equal(["--foo", "a b", ElevatedRelaunch.AttemptedFlag, ElevatedRelaunch.WaitForPidFlag, "4242",
            ElevatedRelaunch.LaunchedByFlag, "S-1-5-21-1-2-3-1001"], args);
    }

    [Fact]
    public void Internal_flags_are_not_passed_on_twice()
    {
        var first = ElevatedRelaunch.BuildArguments(["--foo"], 1, "S-1-5-21-9");
        var second = ElevatedRelaunch.BuildArguments(first, 2, "S-1-5-21-9");
        Assert.Equal(["--foo", ElevatedRelaunch.AttemptedFlag, ElevatedRelaunch.WaitForPidFlag, "2", ElevatedRelaunch.LaunchedByFlag, "S-1-5-21-9"], second);
        Assert.Equal(["--foo"], ElevatedRelaunch.StripInternal(second));
    }

    [Fact]
    public void Detects_an_elevated_copy_running_as_another_account()
    {
        var args = ElevatedRelaunch.BuildArguments([], 1, "S-1-5-21-1-2-3-1001");
        Assert.False(ElevatedRelaunch.IsDifferentAccount(args, "S-1-5-21-1-2-3-1001"));
        Assert.False(ElevatedRelaunch.IsDifferentAccount(args, "s-1-5-21-1-2-3-1001"));
        Assert.True(ElevatedRelaunch.IsDifferentAccount(args, "S-1-5-21-1-2-3-500"));
        Assert.False(ElevatedRelaunch.IsDifferentAccount([], "S-1-5-21-1-2-3-500")); // started directly, nothing to compare
    }

    [Fact]
    public void Current_user_sid_is_readable()
    {
        Assert.StartsWith("S-1-5-", ElevatedRelaunch.CurrentUserSid());
    }

    [Fact]
    public void Waits_for_the_previous_process_to_exit()
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c ping -n 2 127.0.0.1 >nul")
        { CreateNoWindow = true, UseShellExecute = false })!;
        var sw = Stopwatch.StartNew();
        ElevatedRelaunch.WaitForParentExit([ElevatedRelaunch.WaitForPidFlag, p.Id.ToString()], TimeSpan.FromSeconds(10));
        Assert.True(p.HasExited);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(9));

        // A PID that no longer exists, a bad value, or no flag at all must not block startup.
        sw.Restart();
        ElevatedRelaunch.WaitForParentExit([ElevatedRelaunch.WaitForPidFlag, p.Id.ToString()], TimeSpan.FromSeconds(10));
        ElevatedRelaunch.WaitForParentExit([ElevatedRelaunch.WaitForPidFlag, "abc"], TimeSpan.FromSeconds(10));
        ElevatedRelaunch.WaitForParentExit([], TimeSpan.FromSeconds(10));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
    }
}
