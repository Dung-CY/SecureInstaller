using System.Security.Cryptography;

namespace Installer.Core.Platform;

public static class MachineKey
{
    /// <summary>32 random bytes kept DPAPI-LocalMachine protected in <c>machine.key</c>, created on first use.</summary>
    public static byte[] Get(string? dir = null)
    {
        dir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller");
        var file = Path.Combine(dir, "machine.key");
        if (File.Exists(file))
        {
            // A damaged key is replaced: it only guards the scan cache, which a rescan rebuilds.
            try
            {
                var old = ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.LocalMachine);
                if (old.Length == 32) return old;
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException) { }
            File.Delete(file);
        }
        var key = RandomNumberGenerator.GetBytes(32);
        SecureDirectory.CreateProtected(dir, SecureDirectory.IsElevated());
        File.WriteAllBytes(file, ProtectedData.Protect(key, null, DataProtectionScope.LocalMachine));
        return key;
    }
}
