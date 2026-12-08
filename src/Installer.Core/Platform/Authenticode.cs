using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Installer.Core.Platform;

public sealed record SignerInfo(string Name, bool Valid);

/// <summary>Reads the embedded Authenticode signer of a file; never runs it and never goes to the network.</summary>
public static class Authenticode
{
    /// <summary>Null when the file has no embedded signature or cannot be read. Never throws.</summary>
    public static SignerInfo? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
            return new SignerInfo(NameOf(cert), Verify(path));
        }
        catch { return null; }
    }

    // Keeps only CN and O of the leaf certificate, in that order; O is left out when absent.
    static string NameOf(X509Certificate2 cert)
    {
        var cn = cert.GetNameInfo(X509NameType.SimpleName, false);
        var o = Part(cert.Subject, "O");
        return o is null ? $"CN={cn}" : $"CN={cn}, O={o}";
    }

    static string? Part(string subject, string key)
    {
        // Values may be quoted ("Foo, Inc."), so split on commas outside quotes.
        var parts = new List<string>();
        var sb = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in subject)
        {
            if (c == '"') quoted = !quoted;
            if (c == ',' && !quoted) { parts.Add(sb.ToString()); sb.Clear(); } else sb.Append(c);
        }
        parts.Add(sb.ToString());
        foreach (var p in parts)
        {
            var t = p.Trim();
            if (!t.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)) continue;
            return t[(key.Length + 1)..].Trim('"');
        }
        return null;
    }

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

    static bool Verify(string path)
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
            return WinVerifyTrust(new IntPtr(-1), ref action, ref data) == 0;
        }
        catch { return false; }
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
