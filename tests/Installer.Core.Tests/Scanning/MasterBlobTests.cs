using Installer.Core.Crypto;
using Installer.Core.Scanning;
using Installer.Core.Vault;

namespace Installer.Core.Tests.Scanning;

public class MasterBlobTests
{
    [Fact]
    public void Sign_then_open_round_trips_and_a_changed_byte_is_tampered()
    {
        var (priv, pub) = CatalogSigner.NewKeyPair();
        var at = new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
        var (json, sig) = MasterBlob.Sign(new[] { new SystemMachine("Lâm Thao", "PC-1", "S1", "Dell") }, at, priv);
        var (savedAt, machines) = MasterBlob.Open(json, sig, pub);
        Assert.Equal(at, savedAt);
        Assert.Equal("S1", machines.Single().Ids);
        Assert.Throws<MasterTamperedException>(() => MasterBlob.Open(json.Replace("S1", "S2"), sig, pub));
        Assert.Throws<MasterTamperedException>(() => MasterBlob.Open(json, sig, CatalogSigner.NewKeyPair().PublicSpki));
        Assert.Throws<MasterTamperedException>(() => MasterBlob.Open(json, "not base64!", pub));
    }
}
