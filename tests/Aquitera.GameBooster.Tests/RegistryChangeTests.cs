using Aquitera.GameBooster.Optimizer;
using Microsoft.Win32;

namespace Aquitera.GameBooster.Tests;

public class RegistryChangeTests
{
    private static RegistryValueChange Change(RegistrySandbox sb, string name, RegistryValueKind kind, object target) =>
        new(RegHive.CurrentUser, sb.KeyPath, name, kind, target);

    [Fact]
    public void Absent_value_and_key_are_removed_again_on_restore()
    {
        using var sb = new RegistrySandbox();
        var change = Change(sb, "Flag", RegistryValueKind.DWord, 1);

        var snapshot = change.Capture();
        Assert.False(snapshot.Existed);
        Assert.False(change.IsAtTarget());

        change.Apply();
        Assert.True(change.IsAtTarget());
        Assert.Equal(1, sb.Get("Flag").Value);

        new SnapshotRestorer().Restore(snapshot);
        Assert.Null(sb.Get("Flag").Value);
        Assert.False(sb.KeyExists()); // we created the key, so restore removes it
    }

    [Fact]
    public void Existing_dword_is_restored_exactly()
    {
        using var sb = new RegistrySandbox();
        sb.Set("Flag", 7, RegistryValueKind.DWord);
        var change = Change(sb, "Flag", RegistryValueKind.DWord, 0);

        var snapshot = change.Capture();
        change.Apply();
        Assert.Equal(0, sb.Get("Flag").Value);

        new SnapshotRestorer().Restore(snapshot);
        Assert.Equal(7, sb.Get("Flag").Value);
        Assert.True(sb.KeyExists());
    }

    [Fact]
    public void Original_value_kind_is_preserved_even_when_it_differs_from_target_kind()
    {
        using var sb = new RegistrySandbox();
        sb.Set("Flag", "1", RegistryValueKind.String);
        var change = Change(sb, "Flag", RegistryValueKind.DWord, 1);

        Assert.False(change.IsAtTarget()); // "1" as REG_SZ is not DWORD 1
        var snapshot = change.Capture();
        change.Apply();

        new SnapshotRestorer().Restore(snapshot);
        var (value, kind) = sb.Get("Flag");
        Assert.Equal("1", value);
        Assert.Equal(RegistryValueKind.String, kind);
    }

    [Fact]
    public void High_dword_values_round_trip()
    {
        using var sb = new RegistrySandbox();
        sb.Set("Big", unchecked((int)0xFFFFFFFE), RegistryValueKind.DWord);
        var change = Change(sb, "Big", RegistryValueKind.DWord, 0);
        var snapshot = change.Capture();
        change.Apply();
        new SnapshotRestorer().Restore(snapshot);
        Assert.Equal(unchecked((int)0xFFFFFFFE), sb.Get("Big").Value);
    }

    [Fact]
    public void Multistring_and_binary_originals_are_restored()
    {
        using var sb = new RegistrySandbox();
        sb.Set("Multi", new[] { "a", "b c" }, RegistryValueKind.MultiString);
        sb.Set("Bin", new byte[] { 1, 2, 3, 255 }, RegistryValueKind.Binary);

        var multi = Change(sb, "Multi", RegistryValueKind.String, "x");
        var bin = Change(sb, "Bin", RegistryValueKind.DWord, 5);
        var s1 = multi.Capture();
        var s2 = bin.Capture();
        multi.Apply();
        bin.Apply();

        var restorer = new SnapshotRestorer();
        restorer.Restore(s1);
        restorer.Restore(s2);
        Assert.Equal(new[] { "a", "b c" }, (string[])sb.Get("Multi").Value!);
        Assert.Equal(new byte[] { 1, 2, 3, 255 }, (byte[])sb.Get("Bin").Value!);
    }

    [Fact]
    public void Absent_value_counts_as_at_target_only_when_windows_default_matches()
    {
        using var sb = new RegistrySandbox();
        var matching = new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "V", RegistryValueKind.DWord, 0) { WindowsDefaultWhenAbsent = 0 };
        var different = new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "V", RegistryValueKind.DWord, 1) { WindowsDefaultWhenAbsent = 0 };
        var unknown = new RegistryValueChange(RegHive.CurrentUser, sb.KeyPath, "V", RegistryValueKind.DWord, 0);

        Assert.True(matching.IsAtTarget());
        Assert.Contains("Windows default", matching.CurrentValueDisplay());
        Assert.False(different.IsAtTarget());
        Assert.False(unknown.IsAtTarget());

        sb.Set("V", 1, RegistryValueKind.DWord); // an explicit value always wins over the default
        Assert.False(matching.IsAtTarget());
        Assert.True(different.IsAtTarget());
    }

    [Fact]
    public void Unsupported_target_kind_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new RegistryValueChange(RegHive.CurrentUser, @"Software\X", "Y", RegistryValueKind.Binary, new byte[] { 1 }));
    }
}
