using Installer.Core.Install;

namespace Installer.Core.Tests.Platform;

/// <summary>Builds a minimal .msi database holding only a Property table.</summary>
internal static class TestMsi
{
    public static void Create(string path, string upgradeCode)
    {
        Check(MsiNative.MsiOpenDatabaseW(path, MsiNative.MSIDBOPEN_CREATE, out var db));
        try
        {
            Run(db, "CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` CHAR(0) NOT NULL LOCALIZABLE PRIMARY KEY `Property`)");
            Run(db, $"INSERT INTO `Property` (`Property`, `Value`) VALUES ('UpgradeCode', '{upgradeCode}')");
            Check(MsiNative.MsiDatabaseCommit(db));
        }
        finally { MsiNative.MsiCloseHandle(db); }
    }

    static void Run(IntPtr db, string sql)
    {
        Check(MsiNative.MsiDatabaseOpenViewW(db, sql, out var view));
        try { Check(MsiNative.MsiViewExecute(view, IntPtr.Zero)); }
        finally { MsiNative.MsiCloseHandle(view); }
    }

    static void Check(uint rc) { if (rc != 0) throw new InvalidOperationException("msi error " + rc); }
}
