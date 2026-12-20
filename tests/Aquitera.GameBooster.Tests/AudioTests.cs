using Aquitera.GameBooster.Audio;
using Aquitera.GameBooster.Diagnostics;
using Aquitera.GameBooster.Games;
using Xunit;
using Xunit.Abstractions;

namespace Aquitera.GameBooster.Tests;

public class GameAudioCatalogTests
{
    [Fact]
    public void Embedded_catalog_loads_and_covers_the_requested_games()
    {
        var c = GameAudioCatalog.LoadEmbedded();
        Assert.Equal(1, c.SchemaVersion);
        foreach (var id in new[] { "cod", "fortnite", "apex", "valorant", "cs2", "r6", "overwatch2" })
            Assert.Contains(c.Games, g => g.Id == id);
        Assert.NotEmpty(c.General);
        Assert.All(c.Games, g =>
        {
            Assert.NotEmpty(g.Sources);
            Assert.All(g.Sources, s => Assert.StartsWith("https://", s.Url));
            Assert.All(g.Settings, s => Assert.False(string.IsNullOrWhiteSpace(s.Why)));
        });
    }

    [Fact]
    public void Profiles_with_an_own_spatial_option_name_it()
    {
        var c = GameAudioCatalog.LoadEmbedded();
        Assert.Equal("3D Headphones", c.Games.Single(g => g.Id == "fortnite").OwnSpatialOption);
        Assert.Equal("HRTF", c.Games.Single(g => g.Id == "valorant").OwnSpatialOption);
        Assert.False(c.Games.Single(g => g.Id == "apex").HasOwnSpatialOption);
    }

    private const string Valid = """
        { "schemaVersion": 1, "reviewed": "2026-12-20", "policy": "p", "general": [],
          "games": [ { "id": "x", "name": "X", "libraryIds": [], "executables": ["x.exe"], "ownSpatialOption": null,
                       "settings": [ { "setting": "S", "value": "V", "why": "W", "basis": "community", "headWornOnly": false } ],
                       "notes": [], "sources": [ { "title": "t", "url": "https://example.org/x" } ] } ] }
        """;

    [Fact]
    public void Parse_accepts_a_minimal_valid_catalog() =>
        Assert.Equal(RecommendationBasis.Community, GameAudioCatalog.Parse(Valid).Games[0].Settings[0].Basis);

    [Theory]
    [InlineData("\"sources\": [ { \"title\": \"t\", \"url\": \"https://example.org/x\" } ]", "\"sources\": []", "no source")]
    [InlineData("https://example.org/x", "http://example.org/x", "https")]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 2", "schema")]
    [InlineData("\"executables\": [\"x.exe\"]", "\"executables\": []", "cannot be detected")]
    [InlineData("\"why\": \"W\"", "\"why\": \"\"", "reason")]
    public void Parse_rejects_unusable_entries(string from, string to, string expected)
    {
        var ex = Assert.Throws<FormatException>(() => GameAudioCatalog.Parse(Valid.Replace(from, to)));
        Assert.Contains(expected, ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}

public class GameAudioMatcherTests
{
    private static readonly GameAudioCatalog Catalog = GameAudioCatalog.LoadEmbedded();

    [Fact]
    public void Matches_library_ids_as_the_scanners_produce_them()
    {
        var library = new[]
        {
            new GameInstall("Epic Games", "Fortnite", "Fortnite", @"D:\Epic\Fortnite", null, null),
            new GameInstall("Steam", "1172470", "Apex Legends", @"D:\Steam\steamapps\common\Apex Legends", null, null),
        };
        var m = GameAudioMatcher.Match(Catalog.Games, library, []);
        Assert.Equal(GameAudioPresence.Installed, m.Single(x => x.Profile.Id == "fortnite").Presence);
        Assert.Equal("Steam", m.Single(x => x.Profile.Id == "apex").Platform);
        Assert.Equal(GameAudioPresence.NotDetected, m.Single(x => x.Profile.Id == "cod").Presence);
    }

    [Fact]
    public void Running_process_wins_and_sorts_first_case_insensitively()
    {
        var library = new[] { new GameInstall("Steam", "1172470", "Apex Legends", @"D:\Apex", null, null) };
        var m = GameAudioMatcher.Match(Catalog.Games, library, ["explorer.exe", "COD.EXE", "r5apex_dx12.exe"]);
        Assert.Equal(GameAudioPresence.Running, m[0].Presence);
        Assert.Equal(GameAudioPresence.Running, m.Single(x => x.Profile.Id == "cod").Presence);
        Assert.Equal(GameAudioPresence.Running, m.Single(x => x.Profile.Id == "apex").Presence);
    }
}

public class CompetitiveAudioAdvisorTests
{
    private static readonly GameAudioCatalog Catalog = GameAudioCatalog.LoadEmbedded();

    private static AudioEndpointInfo Endpoint(EndpointFormFactor ff = EndpointFormFactor.Headphones, int rate = 48000, int ch = 2,
        SpatialAudioState spatial = SpatialAudioState.Off) =>
        new("{0.0.0.00000000}.{test}", "Test device", ff, rate, ch, 32, spatial, null);

    private static AudioSnapshot Snapshot(AudioEndpointInfo? output, bool mono = false, int? ducking = 3) =>
        new(output, output, mono, ducking, [], DateTime.UtcNow);

    private static IReadOnlyList<GameAudioMatch> Games(params string[] installedIds) =>
        Catalog.Games.Select(p => new GameAudioMatch(p,
            installedIds.Contains(p.Id) ? GameAudioPresence.Installed : GameAudioPresence.NotDetected,
            installedIds.Contains(p.Id) ? "Steam" : null)).ToList();

    private static IEnumerable<string> Ids(IReadOnlyList<Finding> f) => f.Select(x => x.Id);

    [Fact]
    public void Clean_stereo_headphones_setup_produces_no_findings() =>
        Assert.Empty(CompetitiveAudioAdvisor.Analyze(Snapshot(Endpoint()), Games("fortnite", "cod")));

    [Fact]
    public void Hands_free_rate_is_a_high_confidence_warning()
    {
        var f = CompetitiveAudioAdvisor.Analyze(Snapshot(Endpoint(EndpointFormFactor.Headset, rate: 16000, ch: 1)), Games());
        var w = Assert.Single(f, x => x.Id == "audio.narrowband-output");
        Assert.Equal(FindingSeverity.Warning, w.Severity);
        Assert.Equal(Confidence.High, w.Confidence);
        Assert.Contains(w.MeasuredFacts, s => s.Contains("16"));
    }

    [Fact]
    public void Spatial_on_with_an_hrtf_game_warns_about_stacking_and_names_the_option()
    {
        var f = CompetitiveAudioAdvisor.Analyze(Snapshot(Endpoint(spatial: SpatialAudioState.Active)), Games("fortnite"));
        var w = Assert.Single(f, x => x.Id == "audio.spatial-stacking");
        Assert.Contains(w.MeasuredFacts, s => s.Contains("3D Headphones"));
        Assert.DoesNotContain("audio.spatial-on", Ids(f));
    }

    [Fact]
    public void Spatial_on_without_hrtf_games_is_only_information()
    {
        var f = CompetitiveAudioAdvisor.Analyze(Snapshot(Endpoint(spatial: SpatialAudioState.Active)), Games("apex", "cs2"));
        Assert.Equal(FindingSeverity.Info, Assert.Single(f, x => x.Id == "audio.spatial-on").Severity);
    }

    [Fact]
    public void Unknown_spatial_state_never_fires()
    {
        var f = CompetitiveAudioAdvisor.Analyze(Snapshot(Endpoint(spatial: SpatialAudioState.Unknown)), Games("fortnite"));
        Assert.DoesNotContain(f, x => x.Id.StartsWith("audio.spatial"));
    }

    [Fact]
    public void Multichannel_only_flags_head_worn_devices()
    {
        Assert.Contains("audio.headset-multichannel", Ids(CompetitiveAudioAdvisor.Analyze(Snapshot(Endpoint(EndpointFormFactor.Headset, ch: 8)), Games())));
        Assert.DoesNotContain("audio.headset-multichannel", Ids(CompetitiveAudioAdvisor.Analyze(Snapshot(Endpoint(EndpointFormFactor.Speakers, ch: 8)), Games())));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void Ducking_is_suggested_unless_set_to_do_nothing(int? pref, bool expected) =>
        Assert.Equal(expected, Ids(CompetitiveAudioAdvisor.Analyze(Snapshot(Endpoint(), ducking: pref), Games())).Contains("audio.ducking"));

    [Fact]
    public void Mono_is_a_warning() =>
        Assert.Equal(FindingSeverity.Warning,
            Assert.Single(CompetitiveAudioAdvisor.Analyze(Snapshot(Endpoint(), mono: true), Games())).Severity);

    [Fact]
    public void Speakers_with_hrtf_games_get_an_explanation()
    {
        var f = CompetitiveAudioAdvisor.Analyze(Snapshot(Endpoint(EndpointFormFactor.Speakers)), Games("valorant"));
        Assert.Contains("HRTF (VALORANT)", Assert.Single(f, x => x.Id == "audio.speakers-hrtf").Recommendation);
    }

    [Fact]
    public void No_output_device_gives_a_single_finding() =>
        Assert.Equal("audio.no-output", Assert.Single(CompetitiveAudioAdvisor.Analyze(Snapshot(null, ducking: null), Games("fortnite"))).Id);
}

public class WindowsAudioInspectorTests(ITestOutputHelper output)
{
    [Fact]
    public void Reads_the_real_audio_setup_without_changing_it()
    {
        var snap = new WindowsAudioInspector().Inspect();
        foreach (var w in snap.Warnings) output.WriteLine($"warning: {w}");
        Assert.NotNull(snap.MonoAudioOn);
        if (snap.DefaultOutput is { } o)
        {
            output.WriteLine($"output: {o.FriendlyName} | {o.FormFactor} | {o.SampleRateHz} Hz | {o.Channels} ch | {o.BitsPerSample} bit | spatial {o.Spatial} (max objects {o.SpatialMaxDynamicObjects})");
            Assert.False(string.IsNullOrWhiteSpace(o.FriendlyName));
            Assert.InRange(o.SampleRateHz ?? 0, 8000, 768000);
            Assert.InRange(o.Channels ?? 0, 1, 32);
            Assert.NotEqual(SpatialAudioState.Unknown, o.Spatial);
        }
        if (snap.DefaultCommunicationsOutput is { } c) output.WriteLine($"communications: {c.FriendlyName} | {c.SampleRateHz} Hz | {c.Channels} ch");
        output.WriteLine($"mono: {snap.MonoAudioOn} | ducking preference: {snap.DuckingPreference?.ToString() ?? "absent (Windows default)"}");
    }
}
