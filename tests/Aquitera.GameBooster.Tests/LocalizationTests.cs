using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aquitera.GameBooster.Core.Localization;
using Aquitera.GameBooster.Core.Optimization;
using Xunit;

namespace Aquitera.GameBooster.Tests;

/// <summary>
/// The French table must cover every text the interface can show. These tests read the source code itself:
/// a new L.T/L.F string or {l:Tr} text without a French entry fails the build's test run.
/// </summary>
public sealed partial class LocalizationTests
{
    private static readonly IReadOnlyDictionary<string, string> French = L.Table(L.French);

    [Fact]
    public void Every_wrapped_text_in_the_source_has_a_French_translation()
    {
        var missing = SourceKeys().Where(k => !French.TryGetValue(k, out var fr) || string.IsNullOrWhiteSpace(fr)).ToList();
        Assert.True(missing.Count == 0, "Missing French translations:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Texts_built_at_run_time_have_a_French_translation()
    {
        var keys = new List<string>();
        keys.AddRange(Enum.GetNames<OptimizationCategory>());
        keys.AddRange(["Safe mode", "Balanced mode", "Advanced mode", "All"]);

        // Game Audio page: explanations and notes are translated; in-game setting names stay as in the games' menus.
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "src", "Aquitera.GameBooster.Audio", "Profiles", "game-audio-profiles.json")));
        foreach (var g in doc.RootElement.GetProperty("general").EnumerateArray())
            keys.AddRange(new[] { "setting", "value", "why" }.Select(p => g.GetProperty(p).GetString()!));
        foreach (var game in doc.RootElement.GetProperty("games").EnumerateArray())
        {
            keys.AddRange(game.GetProperty("settings").EnumerateArray().Select(s => s.GetProperty("why").GetString()!));
            keys.AddRange(game.GetProperty("notes").EnumerateArray().Select(n => n.GetString()!));
        }

        var missing = keys.Distinct().Where(k => !French.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0, "Missing French translations:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Translations_keep_the_same_placeholders_and_format_without_error()
    {
        var problems = new List<string>();
        foreach (var (en, fr) in French)
        {
            var a = Placeholders(en);
            var b = Placeholders(fr);
            if (!a.SequenceEqual(b)) { problems.Add($"{en} => {fr}"); continue; }
            if (a.Count == 0) continue;
            // A sample value of the kind each placeholder formats: hex needs an integer, d/t/T a date.
            var args = new object[a.Max(p => p.Index) + 1];
            for (var i = 0; i < args.Length; i++) args[i] = 1.5;
            foreach (var (index, spec) in a)
                args[index] = spec.Contains(":X") ? 255 : spec is { } s && (s.EndsWith(":d}") || s.EndsWith(":t}") || s.EndsWith(":T}")) ? DateTime.Now : 1.5;
            try { _ = string.Format(CultureInfo.GetCultureInfo("fr-FR"), fr, args); }
            catch (FormatException) { problems.Add($"bad format: {fr}"); }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Xaml_has_no_hard_coded_interface_text()
    {
        var allowed = new HashSet<string> { "AQUITERA", "Game Booster Ultimate", "CPU" };
        var found = new List<string>();
        foreach (var file in XamlFiles())
            foreach (Match m in HardCodedText().Matches(File.ReadAllText(file)))
                if (!allowed.Contains(m.Groups[2].Value))
                    found.Add($"{Path.GetFileName(file)}: {m.Value}");
        Assert.True(found.Count == 0, "Wrap these in {l:Tr '...'}:\n" + string.Join("\n", found));
    }

    [Fact]
    public void Translate_falls_back_to_English()
    {
        Assert.Equal("Tableau de bord", L.Translate(L.French, "Dashboard"));
        Assert.Equal("Dashboard", L.Translate(L.English, "Dashboard"));
        Assert.Equal("Not in the table", L.Translate(L.French, "Not in the table"));
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("fr", "fr")]
    public void Explicit_language_setting_wins(string setting, string expected) => Assert.Equal(expected, L.Resolve(setting));

    [Fact]
    public void System_setting_follows_the_Windows_display_language()
    {
        var saved = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-CA");
            Assert.Equal(L.French, L.Resolve("system"));
            Assert.Equal(L.French, L.Resolve(null));
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(L.English, L.Resolve("system"));
        }
        finally { CultureInfo.CurrentUICulture = saved; }
    }

    // ---------------- source scanning ----------------

    private static IReadOnlyList<string> SourceKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src"), "*.cs", SearchOption.AllDirectories).Where(NotBuildOutput))
            foreach (Match m in CSharpCall().Matches(File.ReadAllText(file)))
                keys.Add(UnescapeCSharp(m.Groups[1].Value));
        foreach (var file in XamlFiles())
            foreach (Match m in XamlTr().Matches(File.ReadAllText(file)))
                keys.Add(m.Groups[1].Value.Replace("\\'", "'").Replace("&amp;", "&").Replace("&quot;", "\"").Replace("&lt;", "<").Replace("&gt;", ">"));
        Assert.True(keys.Count > 400, $"Only {keys.Count} texts found: the source scan is broken.");
        return keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<string> XamlFiles() =>
        Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src"), "*.xaml", SearchOption.AllDirectories).Where(NotBuildOutput);

    private static bool NotBuildOutput(string path) =>
        !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}");

    private static List<(int Index, string Spec)> Placeholders(string s) =>
        Placeholder().Matches(s).Select(m => (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m.Value)).OrderBy(p => p.Item2, StringComparer.Ordinal).ToList();

    private static string UnescapeCSharp(string s)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { sb.Append(s[i]); continue; }
            var n = s[++i];
            sb.Append(n switch { 'n' => "\n", 't' => "\t", '"' => "\"", '\\' => "\\", '\'' => "'", _ => "\\" + n });
        }
        return sb.ToString();
    }

    private static string RepoRoot([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));

    [GeneratedRegex("""\bL\.[TF]\(\s*"((?:[^"\\]|\\.)*)"(?=\s*[,)])""")]
    private static partial Regex CSharpCall();

    [GeneratedRegex(@"\{l:Tr\s+'((?:[^'\\]|\\.)*)'\}")]
    private static partial Regex XamlTr();

    [GeneratedRegex(@"\b(Text|Content|Header|ToolTip)=""([^{""]*[A-Za-z][^""]*)""")]
    private static partial Regex HardCodedText();

    [GeneratedRegex(@"\{(\d+)(?:[,:][^}]*)?\}")]
    private static partial Regex Placeholder();
}
