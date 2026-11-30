using System.Text;
using Installer.Core.Server;
using Installer.Packager;

namespace Installer.Core.Tests.Packager;

public class PushServerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));

    public PushServerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Temp_passwords_go_to_a_bom_csv_that_is_never_overwritten()
    {
        var path = Path.Combine(_dir, "mật khẩu tạm.csv");
        var accounts = new[]
        {
            new MigratedAccount("bob", AccountRole.Centre, "Abc234defG"),
            new MigratedAccount("Lâm, Thao", AccountRole.Admin, "Xyz789mnpQ"),
        };
        Assert.Equal(2, Program.WritePasswords(path, accounts));
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(new[] { "Tên đăng nhập,Vai trò,Mật khẩu tạm", "bob,Cán bộ trung tâm,Abc234defG", "\"Lâm, Thao\",Quản trị,Xyz789mnpQ" }, lines);

        Assert.Throws<IOException>(() => Program.WritePasswords(path, accounts));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }
}
