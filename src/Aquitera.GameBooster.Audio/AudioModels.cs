using Aquitera.GameBooster.Core.Localization;
namespace Aquitera.GameBooster.Audio;

/// <summary>Values of PKEY_AudioEndpoint_FormFactor (EndpointFormFactor in mmdeviceapi.h).</summary>
public enum EndpointFormFactor
{
    RemoteNetworkDevice = 0,
    Speakers = 1,
    LineLevel = 2,
    Headphones = 3,
    Microphone = 4,
    Headset = 5,
    Handset = 6,
    UnknownDigitalPassthrough = 7,
    Spdif = 8,
    DigitalAudioDisplayDevice = 9,
    Unknown = 10,
}

public static class EndpointFormFactorExtensions
{
    /// <summary>Worn on the head: in-game HRTF / 3D-headphone options are designed for these.</summary>
    public static bool IsHeadWorn(this EndpointFormFactor f) => f is EndpointFormFactor.Headphones or EndpointFormFactor.Headset;

    public static string Display(this EndpointFormFactor f) => f switch
    {
        EndpointFormFactor.Headphones => L.T("headphones"),
        EndpointFormFactor.Headset => L.T("headset (headphones + microphone)"),
        EndpointFormFactor.Speakers => L.T("speakers"),
        EndpointFormFactor.DigitalAudioDisplayDevice => L.T("monitor or TV (HDMI / DisplayPort)"),
        EndpointFormFactor.Spdif => L.T("S/PDIF digital output"),
        EndpointFormFactor.LineLevel => L.T("line out"),
        EndpointFormFactor.Handset => L.T("handset"),
        EndpointFormFactor.RemoteNetworkDevice => L.T("network audio device"),
        _ => L.T("unknown type"),
    };
}

/// <summary>
/// Spatial audio state of an endpoint, from ISpatialAudioClient (IsSpatialAudioStreamAvailable and
/// GetMaxDynamicObjectCount). Active = a spatial renderer (Windows Sonic, Dolby Atmos, DTS…) is turned on:
/// a stream is available and the renderer offers dynamic objects.
/// </summary>
public enum SpatialAudioState { Unknown, Off, Active }

/// <summary>An audio output endpoint as Windows reports it. Every field is read, none inferred.</summary>
public sealed record AudioEndpointInfo(
    string Id,
    string FriendlyName,
    EndpointFormFactor FormFactor,
    int? SampleRateHz,
    int? Channels,
    int? BitsPerSample,
    SpatialAudioState Spatial,
    uint? SpatialMaxDynamicObjects);

/// <summary>Everything the competitive-audio rules need, collected at one point in time.</summary>
public sealed record AudioSnapshot(
    AudioEndpointInfo? DefaultOutput,
    AudioEndpointInfo? DefaultCommunicationsOutput,
    bool? MonoAudioOn,
    int? DuckingPreference,
    IReadOnlyList<string> Warnings,
    DateTime CollectedUtc)
{
    /// <summary>UserDuckingPreference 3 = "Do nothing". Absent means Windows' default (1, reduce other sounds by 80 %).</summary>
    public bool CommunicationsDuckingOff => DuckingPreference == 3;
}
