using Aquitera.GameBooster.Core.Localization;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;

namespace Aquitera.GameBooster.Security;

/// <param name="Signer">Certificate common name (CN).</param>
/// <param name="Organization">Certificate organization (O), e.g. "Intel Corporation".</param>
public sealed record SignatureInfo(bool IsTrusted, string? Signer, string? Organization, string Status);

/// <summary>
/// Verifies the embedded Authenticode signature of an executable with WinVerifyTrust,
/// offline (no revocation download). Aquitera only launches external tools that pass this check.
/// </summary>
public static class AuthenticodeVerifier
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    public static SignatureInfo Verify(string path)
    {
        if (!File.Exists(path)) return new SignatureInfo(false, null, null, L.T("File not found"));
        var rc = WinVerify(Path.GetFullPath(path));
        var subject = TryGetSubject(path);
        var cn = SubjectPart(subject, "CN");
        var org = SubjectPart(subject, "O");
        return rc == 0
            ? new SignatureInfo(true, cn, org, L.T("Valid signature"))
            : new SignatureInfo(false, cn, org, Describe(rc));
    }

    public static string? SubjectPart(string? subject, string key)
    {
        if (subject is null) return null;
        foreach (var part in subject.Split(", "))
            if (part.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
                return part[(key.Length + 1)..].Trim('"');
        return null;
    }

    private static string Describe(int rc) => unchecked((uint)rc) switch
    {
        0x800B0100 => L.T("Not signed"),
        0x80096010 => L.T("The file was modified after it was signed"),
        0x800B0109 => L.T("Signed with a certificate that is not trusted on this PC"),
        0x800B0101 => L.T("The signing certificate has expired"),
        0x800B010C => L.T("The signing certificate was revoked"),
        0x800B0111 => L.T("The signature is explicitly distrusted"),
        var u => L.F("Signature not valid (0x{0:X8})", u),
    };

    private static string? TryGetSubject(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057
            return X509Certificate.CreateFromSignedFile(path).Subject;
#pragma warning restore SYSLIB0057
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException)
        {
            return null;
        }
    }

    private static int WinVerify(string path)
    {
        var fileInfo = new WinTrustFileInfo
        {
            cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
            pcwszFilePath = path,
        };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = 2,              // WTD_UI_NONE
                fdwRevocationChecks = 0,     // WTD_REVOKE_NONE
                dwUnionChoice = 1,           // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 1,           // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x10 | 0x1000, // WTD_REVOCATION_CHECK_NONE | WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            var action = GenericVerifyV2;
            var rc = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            data.dwStateAction = 2;          // WTD_STATEACTION_CLOSE
            WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            return rc;
        }
        finally
        {
            Marshal.DestroyStructure<WinTrustFileInfo>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionId, ref WinTrustData pWvtData);
}

public static class Privileges
{
    private static readonly SecurityIdentifier PerformanceLogUsers = new("S-1-5-32-559");

    public static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool IsPerformanceLogUser()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(PerformanceLogUsers);
    }

    /// <summary>ETW real-time tracing (PresentMon) needs an elevated token or Performance Log Users membership.</summary>
    public static bool CanUseEtwTracing() => IsElevated() || IsPerformanceLogUser();
}
