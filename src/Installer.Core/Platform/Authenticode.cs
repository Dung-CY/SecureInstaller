using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Installer.Core.Platform;

/// <param name="ChainUntrusted">Not valid only because the chain does not reach a root this PC trusts (an offline PC missing a root).</param>
public sealed record SignerInfo(string Name, bool Valid, bool ChainUntrusted = false);

/// <summary>Reads the embedded Authenticode signer of a file; never runs it and never goes to the network.</summary>
public static class Authenticode
{
    /// <summary>Null when the file has no embedded signature or cannot be read. Never throws.</summary>
    public static SignerInfo? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var raw = X509Certificate.CreateFromSignedFile(path);
            using var cert = new X509Certificate2(raw);
            var rc = Verify(path);
            return new SignerInfo(NameOf(cert.SubjectName), rc == 0, rc is CERT_E_UNTRUSTEDROOT or CERT_E_CHAINING);
        }
        catch { return null; }
    }

    // Keeps only CN and O of the leaf certificate, in that order; a missing part is left out.
    internal static string NameOf(X500DistinguishedName subject)
    {
        string? cn = null, o = null;
        foreach (var rdn in subject.EnumerateRelativeDistinguishedNames())
        {
            if (rdn.HasMultipleElements) continue;
            var oid = rdn.GetSingleElementType().Value;
            if (oid == "2.5.4.3") cn ??= rdn.GetSingleElementValue();
            else if (oid == "2.5.4.10") o ??= rdn.GetSingleElementValue();
        }
        return string.Join(", ", new[] { cn is null ? null : "CN=" + cn, o is null ? null : "O=" + o }.Where(x => x != null));
    }

    const int CERT_E_UNTRUSTEDROOT = unchecked((int)0x800B0109), CERT_E_CHAINING = unchecked((int)0x800B010A);
    const uint WTD_UI_NONE = 2, WTD_REVOKE_NONE = 0, WTD_CHOICE_FILE = 1;
    const uint WTD_STATEACTION_VERIFY = 1, WTD_STATEACTION_CLOSE = 2, WTD_CACHE_ONLY_URL_RETRIEVAL = 0x1000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WinTrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WinTrustData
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

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WinTrustData data);

    static int Verify(string path)
    {
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var file = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        var pathPtr = Marshal.StringToHGlobalUni(path);
        var data = new WinTrustData();
        var opened = false;
        try
        {
            Marshal.StructureToPtr(new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), pcwszFilePath = pathPtr }, file, false);
            data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = WTD_REVOKE_NONE,
                dwUnionChoice = WTD_CHOICE_FILE,
                pFile = file,
                dwStateAction = WTD_STATEACTION_VERIFY,
                dwProvFlags = WTD_CACHE_ONLY_URL_RETRIEVAL,
            };
            opened = true;
            return WinVerifyTrust(new IntPtr(-1), ref action, ref data);
        }
        catch { return -1; }
        finally
        {
            if (opened)
            {
                data.dwStateAction = WTD_STATEACTION_CLOSE;
                try { WinVerifyTrust(new IntPtr(-1), ref action, ref data); } catch { }
            }
            Marshal.FreeHGlobal(pathPtr);
            Marshal.FreeHGlobal(file);
        }
    }
}
