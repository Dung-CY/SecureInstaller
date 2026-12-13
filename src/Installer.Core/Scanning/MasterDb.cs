using Installer.Core.Platform;
using System.Text.Json;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Vault;

namespace Installer.Core.Scanning;

/// <summary>
/// "Dữ liệu tổng" inside the vault folder: encrypted with the vault key and signed with the admin signing key, so every
/// account can read it but only an admin can change it, and a file edited or swapped outside the program is refused.
/// Each save keeps the previous version as a backup the admin can restore.
/// </summary>
public sealed class MasterDb(string vaultDir, byte[] vaultKey, byte[] signingPublicSpki, byte[]? signingPrivateKey)
{
    public const string FileName = "du-lieu-tong.enc";

    internal sealed record Payload(DateTimeOffset SavedAt, List<SystemMachine> Machines);

    public static MasterDb For(VaultSession s) => new(Path.Combine(s.Store.Root, "vault"), s.VaultKey,
        Convert.FromBase64String(s.Store.Meta.SigningPublicKeyB64), s.SigningPrivateKey);

    string Enc => Path.Combine(vaultDir, FileName);
    string Bak => Path.Combine(vaultDir, "du-lieu-tong.bak.enc");
    static string Sig(string enc) => enc + ".sig";

    public bool CanWrite => signingPrivateKey != null;

    /// <summary>Empty when there is no file yet; throws <see cref="MasterTamperedException"/> when it fails the check.</summary>
    public List<SystemMachine> Read() => File.Exists(Enc) ? Load(Enc).Machines : new();

    Payload Load(string enc)
    {
        try
        {
            var cipher = File.ReadAllBytes(enc);
            if (!CatalogSigner.Verify(cipher, File.ReadAllBytes(Sig(enc)), signingPublicSpki)) throw new MasterTamperedException();
            return JsonSerializer.Deserialize<Payload>(PackageCrypto.DecryptBytes(cipher, vaultKey), Json.Options) ?? throw new MasterTamperedException();
        }
        catch (Exception ex) when (ex is not MasterTamperedException and not IOException and not UnauthorizedAccessException)
        { throw new MasterTamperedException(); }
        catch (FileNotFoundException) { throw new MasterTamperedException(); }
    }

    /// <summary>Admin only. The current version (when it is valid) becomes the backup.</summary>
    public void Save(IEnumerable<SystemMachine> machines)
    {
        var key = signingPrivateKey ?? throw new NotAdminException("Chỉ quản trị viên mới được sửa Dữ liệu tổng.");
        Directory.CreateDirectory(vaultDir);
        if (File.Exists(Enc) && Valid(Enc))
        {
            File.Copy(Enc, Bak, overwrite: true);
            File.Copy(Sig(Enc), Sig(Bak), overwrite: true);
        }
        var cipher = PackageCrypto.EncryptBytes(JsonSerializer.SerializeToUtf8Bytes(new Payload(Clock.Now, machines.ToList()), Json.Options), vaultKey);
        WriteAtomic(Enc, cipher);
        WriteAtomic(Sig(Enc), CatalogSigner.Sign(cipher, key));
    }

    bool Valid(string enc) { try { Load(enc); return true; } catch (Exception) { return false; } }

    static void WriteAtomic(string path, byte[] bytes)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>When and how many machines the backup holds; null when there is no valid backup.</summary>
    public (DateTimeOffset SavedAt, int Count)? BackupInfo()
    {
        try { return File.Exists(Bak) ? Load(Bak) is var p ? (p.SavedAt, p.Machines.Count) : null : null; }
        catch (Exception) { return null; }
    }

    /// <summary>For the server import: the current version (null when there is none; throws <see cref="MasterTamperedException"/>
    /// when it fails the check) and the backup (null when missing or failing the check), with their save times.</summary>
    internal (Payload? Current, Payload? Backup) ReadWithBackup()
    {
        var current = File.Exists(Enc) ? Load(Enc) : null;
        Payload? backup;
        try { backup = File.Exists(Bak) ? Load(Bak) : null; } catch (Exception) { backup = null; }
        return (current, backup);
    }

    /// <summary>Admin only: puts the backup back as the current version.</summary>
    public void RestoreBackup()
    {
        if (signingPrivateKey is null) throw new NotAdminException("Chỉ quản trị viên mới được khôi phục Dữ liệu tổng.");
        Save(Load(Bak).Machines);
    }

    /// <summary>
    /// Once, by an admin: moves the old plain du-lieu-tong.csv in and renames it ".da-chuyen" (to be deleted by hand).
    /// True when it moved.
    /// </summary>
    public bool MigrateFromCsv(string csvPath)
    {
        if (signingPrivateKey is null || File.Exists(Enc) || !File.Exists(csvPath)) return false;
        MasterStore.RequireReadable(csvPath);   // a locked file (open in Excel) would otherwise read as empty
        Save(MasterStore.Read(csvPath));
        File.Move(csvPath, csvPath + ".da-chuyen", overwrite: true);
        return true;
    }
}
