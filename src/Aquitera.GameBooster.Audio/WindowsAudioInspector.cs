using Aquitera.GameBooster.Core.Localization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Aquitera.GameBooster.Audio;

public interface IAudioInspector
{
    AudioSnapshot Inspect();
}

/// <summary>
/// Reads the audio setup through documented Windows APIs only: MMDevice (default endpoints, friendly name,
/// form factor), IAudioClient::GetMixFormat (shared-mode format), ISpatialAudioClient (spatial renderer state)
/// and two documented HKCU values (mono audio, communications ducking). Read-only: nothing is changed.
/// </summary>
public sealed class WindowsAudioInspector : IAudioInspector
{
    public const string AudioKey = @"Software\Microsoft\Multimedia\Audio";
    public const string MonoValue = "AccessibilityMonoMixState";
    public const string DuckingValue = "UserDuckingPreference";

    public AudioSnapshot Inspect()
    {
        var warnings = new List<string>();
        AudioEndpointInfo? output = null, comms = null;
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            output = ReadDefault(enumerator, ERole.Multimedia, warnings);
            comms = ReadDefault(enumerator, ERole.Communications, warnings);
        }
        catch (COMException ex)
        {
            warnings.Add(L.F("Windows audio endpoints could not be read (0x{0:X8}).", ex.HResult));
        }
        finally
        {
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }

        bool? mono = null;
        int? ducking = null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AudioKey);
            mono = key?.GetValue(MonoValue) is int m ? m != 0 : false; // absent = mono off (Windows default)
            ducking = key?.GetValue(DuckingValue) as int?;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            warnings.Add(L.F("Audio preferences could not be read: {0}", ex.Message));
        }
        return new AudioSnapshot(output, comms, mono, ducking, warnings, DateTime.UtcNow);
    }

    private static AudioEndpointInfo? ReadDefault(IMMDeviceEnumerator enumerator, ERole role, List<string> warnings)
    {
        var hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, role, out var device);
        if (hr == E_NOTFOUND) { warnings.Add(L.T("No audio output device is enabled.")); return null; }
        if (hr < 0 || device is null) { warnings.Add(L.F("Default {0} output could not be read (0x{1:X8}).", role, hr)); return null; }
        try { return ReadEndpoint(device, warnings); }
        finally { Marshal.ReleaseComObject(device); }
    }

    internal static AudioEndpointInfo ReadEndpoint(IMMDevice device, List<string> warnings)
    {
        device.GetId(out var id);
        string name = L.T("Unknown device");
        var formFactor = EndpointFormFactor.Unknown;
        if (device.OpenPropertyStore(STGM_READ, out var store) >= 0 && store is not null)
        {
            try
            {
                name = ReadString(store, PKEY_Device_FriendlyName) ?? name;
                if (ReadUInt(store, PKEY_AudioEndpoint_FormFactor) is uint ff && ff <= 10) formFactor = (EndpointFormFactor)ff;
            }
            finally { Marshal.ReleaseComObject(store); }
        }

        int? rate = null, channels = null, bits = null;
        var iidAudioClient = IID_IAudioClient;
        if (device.Activate(ref iidAudioClient, CLSCTX_ALL, IntPtr.Zero, out var clientObj) >= 0 && clientObj is IAudioClient client)
        {
            try
            {
                if (client.GetMixFormat(out var fmt) >= 0 && fmt != IntPtr.Zero)
                {
                    try
                    {
                        var wfx = Marshal.PtrToStructure<WaveFormatEx>(fmt);
                        rate = (int)wfx.nSamplesPerSec;
                        channels = wfx.nChannels;
                        bits = wfx.wBitsPerSample;
                    }
                    finally { Marshal.FreeCoTaskMem(fmt); }
                }
            }
            finally { Marshal.ReleaseComObject(client); }
        }
        else warnings.Add(L.F("Format of \"{0}\" could not be read.", name));

        var spatial = SpatialAudioState.Unknown;
        uint? maxObjects = null;
        var iidSpatial = IID_ISpatialAudioClient;
        var hr = device.Activate(ref iidSpatial, CLSCTX_INPROC_SERVER, IntPtr.Zero, out var spatialObj);
        if (hr >= 0 && spatialObj is ISpatialAudioClient sac)
        {
            try
            {
                if (sac.GetMaxDynamicObjectCount(out var max) >= 0) maxObjects = max;
                var streamIid = IID_ISpatialAudioObjectRenderStream;
                var available = sac.IsSpatialAudioStreamAvailable(ref streamIid, IntPtr.Zero);
                // With no renderer selected, Windows still accepts a spatial stream and folds it down to the
                // device's channels, reporting 0 dynamic objects (seen on the test machine with spatial sound
                // off). A renderer such as Windows Sonic or Dolby Atmos offers dynamic objects.
                spatial = available == 0 && maxObjects > 0 ? SpatialAudioState.Active : SpatialAudioState.Off;
            }
            finally { Marshal.ReleaseComObject(sac); }
        }
        else warnings.Add(L.F("Spatial audio state of \"{0}\" could not be read (0x{1:X8}).", name, hr));

        return new AudioEndpointInfo(id ?? "", name, formFactor, rate, channels, bits, spatial, maxObjects);
    }

    private static string? ReadString(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(ref key, out var pv) < 0) return null;
        try { return pv.vt == VT_LPWSTR && pv.pointer != IntPtr.Zero ? Marshal.PtrToStringUni(pv.pointer) : null; }
        finally { PropVariantClear(ref pv); }
    }

    private static uint? ReadUInt(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(ref key, out var pv) < 0) return null;
        try { return pv.vt == VT_UI4 ? pv.uintValue : null; }
        finally { PropVariantClear(ref pv); }
    }

    // ---- interop (mmdeviceapi.h, audioclient.h, spatialaudioclient.h, propsys.h) ----
    private const int E_NOTFOUND = unchecked((int)0x80070490);
    private const int STGM_READ = 0;
    private const int CLSCTX_INPROC_SERVER = 0x1;
    private const int CLSCTX_ALL = 0x17;
    private const ushort VT_UI4 = 19;
    private const ushort VT_LPWSTR = 31;

    private static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    private static readonly Guid IID_ISpatialAudioClient = new("BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F");
    private static readonly Guid IID_ISpatialAudioObjectRenderStream = new("BAB5F473-B423-477B-85F5-B5A332A04153");
    private static readonly PropertyKey PKEY_Device_FriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    private static readonly PropertyKey PKEY_AudioEndpoint_FormFactor = new(new Guid("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 0);

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant pvar);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    internal enum EDataFlow { Render = 0, Capture = 1, All = 2 }
    internal enum ERole { Console = 0, Multimedia = 1, Communications = 2 }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey(Guid fmtid, int pid)
    {
        public Guid fmtid = fmtid;
        public int pid = pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointer;
        [FieldOffset(8)] public uint uintValue;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore? properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr format);
    }

    [ComImport, Guid("BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISpatialAudioClient
    {
        [PreserveSig] int GetStaticObjectPosition(int type, out float x, out float y, out float z);
        [PreserveSig] int GetNativeStaticObjectTypeMask(out int mask);
        [PreserveSig] int GetMaxDynamicObjectCount(out uint value);
        [PreserveSig] int GetSupportedAudioObjectFormatEnumerator(out IntPtr enumerator);
        [PreserveSig] int GetMaxFrameCount(IntPtr objectFormat, out uint frameCountPerBuffer);
        [PreserveSig] int IsAudioObjectFormatSupported(IntPtr objectFormat);
        [PreserveSig] int IsSpatialAudioStreamAvailable(ref Guid streamUuid, IntPtr auxiliaryInfo);
    }
}
