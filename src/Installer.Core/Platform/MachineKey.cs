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
            return ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.LocalMachine);
        var key = RandomNumberGenerator.GetBytes(32);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(file, ProtectedData.Protect(key, null, DataProtectionScope.LocalMachine));
        return key;
    }
}
