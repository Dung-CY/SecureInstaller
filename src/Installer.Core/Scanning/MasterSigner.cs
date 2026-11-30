using System.Text;
using System.Text.Json;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Vault;

namespace Installer.Core.Scanning;

/// <summary>"Dữ liệu tổng" on the server: the same <c>{ savedAt, machines }</c> payload as <see cref="MasterDb"/>, signed (over the exact UTF-8 bytes of the JSON) with the admin key.</summary>
public static class MasterSigner
{
    public static (string Json, string SigB64) Sign(IEnumerable<SystemMachine> machines, DateTimeOffset savedAt, byte[] signingPrivatePkcs8)
    {
        var json = JsonSerializer.Serialize(new MasterDb.Payload(savedAt, machines.ToList()), Json.Options);
        return (json, Convert.ToBase64String(CatalogSigner.Sign(Encoding.UTF8.GetBytes(json), signingPrivatePkcs8)));
    }

    /// <summary>Throws <see cref="MasterTamperedException"/> when the signature or the payload does not check out.</summary>
    public static (DateTimeOffset SavedAt, List<SystemMachine> Machines) Open(string json, string sigB64, byte[] signingPublicSpki)
    {
        try
        {
            if (!CatalogSigner.Verify(Encoding.UTF8.GetBytes(json), Convert.FromBase64String(sigB64), signingPublicSpki)) throw new MasterTamperedException();
            var p = JsonSerializer.Deserialize<MasterDb.Payload>(json, Json.Options);
            if (p?.Machines is null) throw new MasterTamperedException();
            return (p.SavedAt, p.Machines);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or System.Security.Cryptography.CryptographicException or ArgumentException)
        { throw new MasterTamperedException(); }
    }
}
