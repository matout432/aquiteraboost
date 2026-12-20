using System.Globalization;
using Aquitera.GameBooster.Core.Localization;
using Aquitera.GameBooster.Diagnostics;

namespace Aquitera.GameBooster.Audio;

/// <summary>
/// Competitive-audio rules. Each rule fires only on values read from this PC (<see cref="AudioSnapshot"/>)
/// and on which supported games are installed or running. Windows exposes no supported API to change
/// spatial sound, enhancements or a headset's virtual surround, so these are recommendations with the
/// exact place to change them; communications ducking is applied from the Windows Optimization page.
/// </summary>
public static class CompetitiveAudioAdvisor
{
    /// <summary>At or below this rate the output cannot carry the high frequencies footsteps live in (guides cite ~1.5–8 kHz).</summary>
    public const int NarrowbandMaxRateHz = 16_000;

    public static IReadOnlyList<Finding> Analyze(AudioSnapshot audio, IReadOnlyList<GameAudioMatch> games)
    {
        var findings = new List<Finding>();
        var output = audio.DefaultOutput;
        var detected = games.Where(g => g.Presence != GameAudioPresence.NotDetected).ToList();
        var withOwnSpatial = detected.Where(g => g.Profile.HasOwnSpatialOption).ToList();

        if (output is null)
        {
            findings.Add(new Finding("audio.no-output", FindingSeverity.Info, L.T("No audio output device"),
                [L.T("Windows reports no enabled audio output device.")],
                L.T("Connect or enable a headset or speakers, then select Check again."), Confidence.High,
                L.T("Settings > System > Sound > Output.")));
            return findings;
        }

        NarrowbandOutput(output, findings);
        SpatialStacking(output, withOwnSpatial, findings);
        VirtualSurroundOnHeadset(output, withOwnSpatial, findings);
        MonoAudio(audio, findings);
        Ducking(audio, findings);
        SpeakersWithHrtfGames(output, withOwnSpatial, findings);

        return findings.OrderByDescending(f => f.Severity).ThenByDescending(f => f.Confidence).ToList();
    }

    private static void NarrowbandOutput(AudioEndpointInfo o, List<Finding> findings)
    {
        if (o.SampleRateHz is not int rate || rate > NarrowbandMaxRateHz) return;
        findings.Add(new Finding("audio.narrowband-output", FindingSeverity.Warning,
            L.T("Game sound is limited to phone-call quality"),
            [
                L.F("Default output \"{0}\" runs at {1} Hz, {2} channel(s).", o.FriendlyName, rate.ToString("N0", CultureInfo.CurrentCulture), o.Channels),
                L.T("That rate cuts everything above about half of it, including much of what footsteps sound like."),
            ],
            L.T("This is typical of a Bluetooth headset in hands-free mode (used while its microphone is on). For games, select the headset's stereo output (often listed as \"Headphones\" or \"Stereo\") as the default device and use another microphone, or use the headset's USB dongle or a cable."),
            Confidence.High,
            L.T("Settings > System > Sound > Output: after switching, Aquitera should show 44,100 Hz or more for the default output.")));
    }

    private static void SpatialStacking(AudioEndpointInfo o, IReadOnlyList<GameAudioMatch> ownSpatial, List<Finding> findings)
    {
        if (o.Spatial != SpatialAudioState.Active) return;
        var facts = new List<string> { L.F("A spatial sound renderer (Windows Sonic, Dolby Atmos or DTS) is on for \"{0}\".", o.FriendlyName) };
        if (ownSpatial.Count > 0)
        {
            facts.AddRange(ownSpatial.Select(g => L.F("{0} ({1}) has its own option: {2}.", g.Profile.Name, Presence(g), g.Profile.OwnSpatialOption)));
            findings.Add(new Finding("audio.spatial-stacking", FindingSeverity.Warning,
                L.T("Two spatial processors for the same sound"), facts,
                L.T("Use one spatializer at a time. For games with their own 3D/HRTF option, turn Windows spatial sound off and enable the game's option; keep Windows Sonic / Dolby Atmos for games without one."),
                Confidence.Medium,
                L.T("Settings > System > Sound > your output device > Spatial audio: Off. Aquitera then shows spatial audio as off.")));
        }
        else
        {
            findings.Add(new Finding("audio.spatial-on", FindingSeverity.Info,
                L.T("Windows spatial sound is on"), facts,
                L.T("Fine for games without their own 3D audio option. If a game offers HRTF or 3D headphones, use only one of the two."),
                Confidence.High,
                L.T("Settings > System > Sound > your output device > Spatial audio.")));
        }
    }

    private static void VirtualSurroundOnHeadset(AudioEndpointInfo o, IReadOnlyList<GameAudioMatch> ownSpatial, List<Finding> findings)
    {
        if (!o.FormFactor.IsHeadWorn() || o.Channels is not int ch || ch <= 2) return;
        findings.Add(new Finding("audio.headset-multichannel", FindingSeverity.Suggestion,
            L.T("Headset presents itself as surround"),
            [
                L.F("\"{0}\" is a {1} but its driver reports {2} channels.", o.FriendlyName, o.FormFactor.Display(), ch),
                L.T("A headset has two speakers: extra channels are usually mixed down by virtual 7.1 / surround in the headset software."),
            ],
            ownSpatial.Count > 0
                ? L.F("Games such as {0} position sound themselves for stereo headphones. Turn virtual surround off in the headset software and set the game to stereo/headphones.", string.Join(", ", ownSpatial.Select(g => g.Profile.Name)))
                : L.T("If a game offers HRTF or 3D headphones, turn virtual surround off in the headset software and use the game's option instead."),
            Confidence.Medium,
            L.T("The headset's own software (or Settings > System > Sound > device > Properties). After switching to stereo, Aquitera should show 2 channels.")));
    }

    private static void MonoAudio(AudioSnapshot a, List<Finding> findings)
    {
        if (a.MonoAudioOn != true) return;
        findings.Add(new Finding("audio.mono", FindingSeverity.Warning, L.T("Mono audio is on"),
            [L.T("Windows mixes left and right channels together (Accessibility > Audio > Mono audio is on).")],
            L.T("Direction cannot be heard in mono. Turn it off unless you need it for hearing in one ear."),
            Confidence.High, L.T("Settings > Accessibility > Audio > Mono audio: Off.")));
    }

    private static void Ducking(AudioSnapshot a, List<Finding> findings)
    {
        if (a.CommunicationsDuckingOff) return;
        var current = a.DuckingPreference switch
        {
            null or 1 => L.T("reduce other sounds by 80 % (Windows default)"),
            0 => L.T("mute all other sounds"),
            2 => L.T("reduce other sounds by 50 %"),
            _ => L.F("value {0}", a.DuckingPreference),
        };
        findings.Add(new Finding("audio.ducking", FindingSeverity.Suggestion,
            L.T("Game sound drops during voice chat"),
            [L.F("Windows communications activity setting: {0}.", current)],
            L.F("Apply \"{0}\" (button below, or the Windows Optimization page). It is backed up and can be restored.", L.T("Keep game sound at full volume during voice chat")),
            Confidence.High, L.T("Control Panel > Sound > Communications tab shows \"Do nothing\" once applied.")));
    }

    private static void SpeakersWithHrtfGames(AudioEndpointInfo o, IReadOnlyList<GameAudioMatch> ownSpatial, List<Finding> findings)
    {
        if (o.FormFactor.IsHeadWorn() || ownSpatial.Count == 0) return;
        if (o.FormFactor is not (EndpointFormFactor.Speakers or EndpointFormFactor.DigitalAudioDisplayDevice)) return;
        findings.Add(new Finding("audio.speakers-hrtf", FindingSeverity.Info,
            L.T("HRTF options are for headphones"),
            [L.F("Default output \"{0}\" is {1}.", o.FriendlyName, o.FormFactor.Display())],
            L.F("Leave {0} off with speakers: HRTF processing assumes each ear hears only its own channel.",
                string.Join(", ", ownSpatial.Select(g => $"{g.Profile.OwnSpatialOption} ({g.Profile.Name})"))),
            Confidence.High, L.T("Each game's audio settings.")));
    }

    private static string Presence(GameAudioMatch m) => m.Presence == GameAudioPresence.Running ? L.T("running now") : L.F("installed via {0}", m.Platform);
}
