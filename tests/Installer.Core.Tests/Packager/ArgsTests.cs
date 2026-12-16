using Installer.Core.Tests.TestData;
using Installer.Packager;

namespace Installer.Core.Tests.Packager;

public class ArgsTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "SI_args_" + Guid.NewGuid().ToString("N")[..8]);

    private static readonly string Usb = Path.Combine("D:", "Dự án 1", "usb");

    public ArgsTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, true); } catch { }
    }

    [Fact]
    public void Parse_add_package_positionals_and_options()
    {
        var p = Args.Parse(new[] { "add-package", Usb, "pkg", "--user", "admin" });
        Assert.Equal("add-package", p.Command);
        Assert.Equal(new[] { Usb, "pkg" }, p.Positionals);
        Assert.Equal("admin", p.Options["user"]);
    }

    [Fact]
    public void Parse_add_bundle_and_remove_bundle()
    {
        var p = Args.Parse(new[] { "add-bundle", Usb, "b.json", "--user", "admin" });
        Assert.Equal("add-bundle", p.Command);
        Assert.Equal(new[] { Usb, "b.json" }, p.Positionals);
        Assert.Equal("admin", p.Options["user"]);
        var r = Args.Parse(new[] { "remove-bundle", Usb, "ke-toan", "--user", "admin" });
        Assert.Equal("remove-bundle", r.Command);
        Assert.Equal(new[] { Usb, "ke-toan" }, r.Positionals);
    }

    [Fact]
    public void Parse_flag_without_value()
    {
        var p = Args.Parse(new[] { "update-package", "r", "id", "f", "--keep-old", "--user", "a" });
        Assert.True(p.Options.ContainsKey("keep-old"));
        Assert.Null(p.Options["keep-old"]);
        Assert.Equal("a", p.Options["user"]);
    }

    [Fact]
    public void Push_commands_are_accepted_and_ask_for_their_server_first()
    {
        var p = Args.Parse(new[] { "push-data", "r", "--server", "srv", "--pin", "x", "--user", "a", "--server-user", "s", "--continue" });
        Assert.Equal(("push-data", "r", "srv"), (p.Command, p.Positionals.Single(), p.Options["server"]));
        Assert.True(p.Options.ContainsKey("continue"));
        Assert.Equal("push-server", Args.Parse(new[] { "push-server", "r" }).Command);
        Assert.Equal(2, Program.Run(new[] { "push-data", "r", "--user", "a" }));     // no --server: usage, no password prompt
    }

    [Fact]
    public void Parse_unknown_command_throws()
    {
        Assert.Throws<ArgumentException>(() => Args.Parse(new[] { "frobnicate", "x" }));
        Assert.Throws<ArgumentException>(() => Args.Parse(Array.Empty<string>()));
    }

    [Fact]
    public void Run_init_then_add_package_returns_0()
    {
        var root = Path.Combine(_tmp, "kho dữ liệu");
        Assert.Equal(0, Program.Run(new[] { "init", root, "--user", "admin", "--password", "pw-123456" }));
        var src = SamplePackage.Create(_tmp);
        Assert.Equal(0, Program.Run(new[] { "add-package", root, src, "--user", "admin", "--password", "pw-123456" }));
        Assert.Equal(1, Program.Run(new[] { "add-package", root, src, "--user", "admin", "--password", "wrong" }));
        Assert.Equal(2, Program.Run(new[] { "add-package", root }));
    }

    [Fact]
    public void Show_all_lets_unit_accounts_and_guests_see_every_package()
    {
        var root = Path.Combine(_tmp, "kho hiện hết");
        Assert.Equal(0, Program.Run(new[] { "init", root, "--user", "admin", "--password", "pw-123456" }));
        Assert.Equal(0, Program.Run(new[] { "add-package", root, SamplePackage.Create(_tmp), "--user", "admin", "--password", "pw-123456" }));
        Assert.Equal(0, Program.Run(new[] { "show-all", root, "--user", "admin", "--password", "pw-123456" }));
        var cat = Installer.Core.Vault.VaultStore.Open(root).Unlock("admin", "pw-123456", DateTimeOffset.UtcNow).Catalog;
        Assert.All(cat.Packages, e => Assert.True(e.ForUnit && e.ForGuest));
    }

    [Fact]
    public void Add_driver_cli_refuses_an_unsigned_driver_with_its_message()
    {
        var root = Path.Combine(_tmp, "kho driver");
        Assert.Equal(0, Program.Run(new[] { "init", root, "--user", "admin", "--password", "pw-123456" }));
        var old = Console.Error;
        var sw = new StringWriter();
        Console.SetError(sw);
        try { Assert.Equal(1, Program.Run(new[] { "add-driver", root, Installer.Core.Tests.Drivers.DriverFixture.Printer(_tmp), "--user", "admin", "--password", "pw-123456" })); }
        finally { Console.SetError(old); }
        Assert.Contains(Installer.Core.Strings.DriverUnsigned, sw.ToString());
        Assert.Equal(2, Program.Run(new[] { "add-driver", root }));
    }

    [Fact]
    public void Core_argument_exception_returns_1()
    {
        var root = Path.Combine(_tmp, "kho");
        Assert.Equal(0, Program.Run(new[] { "init", root, "--user", "admin", "--password", "pw-123456" }));
        Assert.Equal(1, Program.Run(new[] { "add-user", root, "  ", "--role", "user", "--new-password", "x1234567", "--user", "admin", "--password", "pw-123456" }));
    }

    [Fact]
    public void Unknown_command_via_Run_returns_2() => Assert.Equal(2, Program.Run(new[] { "frobnicate" }));

    [Fact]
    public void Bad_role_returns_2()
    {
        var root = Path.Combine(_tmp, "kho");
        Assert.Equal(0, Program.Run(new[] { "init", root, "--user", "admin", "--password", "pw-123456" }));
        Assert.Equal(2, Program.Run(new[] { "add-user", root, "bob", "--role", "root", "--new-password", "x1234567", "--user", "admin", "--password", "pw-123456" }));
    }

    [Fact]
    public void Password_flag_without_value_returns_2_without_prompting()
        => Assert.Equal(2, Program.Run(new[] { "remove-user", _tmp, "bob", "--user", "admin", "--password", "--abc123" }));

    [Fact]
    public void Parse_equals_syntax()
    {
        var p = Args.Parse(new[] { "init", "r", "--password=a=b" });
        Assert.Equal("a=b", p.Options["password"]);
    }

    [Fact]
    public void Fingerprint_prints_vault_code_without_login()
    {
        var root = Path.Combine(_tmp, "kho vân tay");
        Assert.Equal(0, Program.Run(new[] { "init", root, "--user", "admin", "--password", "pw-123456" }));
        var expected = Installer.Core.Vault.VaultStore.Fingerprint(Installer.Core.Vault.VaultStore.Open(root).Meta.SigningPublicKeyB64);
        var old = Console.Out;
        var sw = new StringWriter();
        Console.SetOut(sw);
        try { Assert.Equal(0, Program.Run(new[] { "fingerprint", root })); }
        finally { Console.SetOut(old); }
        Assert.Equal(expected, sw.ToString().Trim());
        Assert.Equal(1, Program.Run(new[] { "fingerprint", Path.Combine(_tmp, "khong-co") }));
    }
}
