using Installer.Core.Platform;

namespace Installer.Core.Tests.Platform;

public class AuthenticodeTests : IDisposable
{
    readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_auth_" + Guid.NewGuid().ToString("N"), "Dự án 1");

    public AuthenticodeTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_tmp)!, true); } catch { } }

    static string Signed => typeof(object).Assembly.Location;

    [Fact]
    public void Signed_runtime_file_reads_Microsoft_and_is_valid()
    {
        var s = Authenticode.Read(Signed);
        Assert.NotNull(s);
        Assert.Contains("O=Microsoft Corporation", s!.Name);
        Assert.StartsWith("CN=", s.Name);
        Assert.True(s.Valid);
    }

    [Fact]
    public void A_flipped_byte_keeps_the_name_but_is_not_valid()
    {
        var p = Path.Combine(_tmp, "bản sao.dll");
        File.Copy(Signed, p);
        using (var f = new FileStream(p, FileMode.Open, FileAccess.ReadWrite))
        {
            f.Position = 0x400;
            var b = f.ReadByte();
            f.Position = 0x400;
            f.WriteByte((byte)(b ^ 0xFF));
        }
        var s = Authenticode.Read(p);
        Assert.NotNull(s);
        Assert.Contains("O=Microsoft Corporation", s!.Name);
        Assert.False(s.Valid);
        Assert.False(s.ChainUntrusted);   // tampered is not "root missing on this PC"
    }

    [Fact]
    public void Unsigned_file_reads_null()
    {
        var p = Path.Combine(_tmp, "ghi chú.txt");
        File.WriteAllText(p, "hello");
        Assert.Null(Authenticode.Read(p));
    }

    [Fact]
    public void Missing_file_reads_null() => Assert.Null(Authenticode.Read(Path.Combine(_tmp, "không có.exe")));

    [Theory]
    [InlineData("CN=Google LLC, O=Google LLC, L=Mountain View, C=US", "CN=Google LLC, O=Google LLC")]
    [InlineData("O=\"Foo, Inc.\", C=VN", "O=Foo, Inc.")]                // no CN: nothing invented
    [InlineData("CN=Bộ gõ, OU=Dev + O=Mixed", "CN=Bộ gõ")]              // a multi-valued part is ignored
    public void Name_keeps_only_cn_and_o(string subject, string expected) =>
        Assert.Equal(expected, Authenticode.NameOf(new System.Security.Cryptography.X509Certificates.X500DistinguishedName(subject)));
}
