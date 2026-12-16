using System.Security.Cryptography.X509Certificates;
using Installer.Core.Platform;
using Installer.Core.Tests.Drivers;
using Xunit;

namespace Installer.Core.Tests.Platform;

/// <summary>On a CurrentUser test store, never the machine's TrustedPublisher.</summary>
public class TrustedPublisherTests : IDisposable
{
    const string StoreName = "SecureInstallerTest";
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_trust_" + Guid.NewGuid().ToString("N"));
    readonly string _thumb;

    public TrustedPublisherTests()
    {
        Directory.CreateDirectory(_tmp);
        var (cat, thumb) = DriverFixture.RealCat();
        File.Copy(cat, Path.Combine(_tmp, "maker.cat"));
        File.WriteAllText(Path.Combine(_tmp, "other.cat"), "not signed");
        _thumb = thumb;
    }

    public void Dispose()
    {
        using (var s = Store()) { s.Open(OpenFlags.ReadWrite); foreach (var c in s.Certificates) s.Remove(c); }
        try { Directory.Delete(_tmp, true); } catch { }
    }

    static X509Store Store() => new(StoreName, StoreLocation.CurrentUser);

    bool Holds()
    {
        using var s = Store();
        s.Open(OpenFlags.ReadOnly);
        return s.Certificates.Find(X509FindType.FindByThumbprint, _thumb, false).Count > 0;
    }

    [Fact]
    public void Trust_removes_what_it_added()
    {
        Assert.False(Holds());
        using (var t = TrustedPublisher.Add(_tmp, _thumb.ToLowerInvariant(), Store()))
        {
            Assert.NotNull(t);
            Assert.True(Holds());
        }
        Assert.False(Holds());
    }

    [Fact]
    public void Trust_keeps_a_certificate_that_was_there()
    {
        using (var s = Store())
        using (var c = new X509Certificate2(X509Certificate.CreateFromSignedFile(Path.Combine(_tmp, "maker.cat"))))
        { s.Open(OpenFlags.ReadWrite); s.Add(c); }
        TrustedPublisher.Add(_tmp, _thumb, Store())!.Dispose();
        Assert.True(Holds());
    }

    [Fact]
    public void Trust_is_null_when_no_cat_carries_the_thumbprint()
    {
        Assert.Null(TrustedPublisher.Add(_tmp, new string('A', 40), Store()));
        Assert.Equal(_thumb, TrustedPublisher.Find(_tmp, _thumb)!.Thumbprint);
    }
}
