using System.Text;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Vault;

namespace Installer.Packager;

internal sealed class UsageException : Exception
{
    public UsageException(string message) : base(message) { }
}

public static class Program
{
    private const string Usage = """
        Cách dùng:
          SecureInstaller.Packager init <root> --user <admin> [--password <pw>]
          SecureInstaller.Packager add-package <root> <folder> --user <u> [--password <pw>]
          SecureInstaller.Packager update-package <root> <id> <folder> [--keep-old] --user <u> [--password <pw>]
          SecureInstaller.Packager remove-package <root> <id> [--version <v>] --user <u> [--password <pw>]
          SecureInstaller.Packager add-bundle <root> <bundle.json> --user <u> [--password <pw>]
          SecureInstaller.Packager remove-bundle <root> <id> --user <u> [--password <pw>]
          SecureInstaller.Packager add-user <root> <name> --role user|admin --new-password <pw> --user <u> [--password <pw>]
          SecureInstaller.Packager remove-user <root> <name> --user <u> [--password <pw>]
          SecureInstaller.Packager export-logs <root> <out.csv> --user <u> [--password <pw>]
          SecureInstaller.Packager import-units <root> <units.csv> --user <u> [--password <pw>]
          SecureInstaller.Packager show-all <root> --user <u> [--password <pw>]
          SecureInstaller.Packager add-driver <root> <thư mục driver|.zip|.cab> --user <u> [--password <pw>]
          SecureInstaller.Packager list <root> --user <u> [--password <pw>]
          SecureInstaller.Packager fingerprint <root>
          SecureInstaller.Packager push-server <root> --server <địa chỉ> [--port 8443] --pin <b64> --user <admin> --server-user <admin máy chủ> --out-passwords <tệp.csv>
          SecureInstaller.Packager push-data <root> --server <địa chỉ> [--port 8443] --pin <b64> --user <admin kho cũ> --server-user <admin máy chủ> [--continue]
        """;

    const string PasswordsFileExists = "Tệp {0} đã có — chọn tên tệp khác (không ghi đè).";

    /// <summary>Writes the migrated accounts' temporary passwords as a UTF-8 BOM CSV; refuses an existing file. Returns the row count.</summary>
    public static int WritePasswords(string path, IReadOnlyList<Installer.Core.Server.MigratedAccount> accounts)
    {
        if (File.Exists(path)) throw new IOException(string.Format(PasswordsFileExists, path));
        CsvExporter.ExportTable(path, new[] { "Tên đăng nhập", "Vai trò", "Mật khẩu tạm" },
            accounts.Select(a => new[] { a.User, a.Role == Installer.Core.Server.AccountRole.Admin ? "Quản trị" : "Cán bộ trung tâm", a.TempPassword }));
        return accounts.Count;
    }

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        return Run(args);
    }

    public static int Run(string[] argv)
    {
        try
        {
            ParsedArgs p;
            try { p = Args.Parse(argv); }
            catch (ArgumentException ex) { throw new UsageException(ex.Message); }
            foreach (var name in new[] { "password", "new-password", "user", "role", "version", "server", "port", "pin", "server-user", "out-passwords" })
                if (p.Options.TryGetValue(name, out var v) && v == null)
                    throw new UsageException($"Tùy chọn --{name} cần một giá trị.");
            return Execute(p);
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }
        catch (CatalogCommitPendingException)
        {
            Console.Error.WriteLine("Thay đổi đã ghi một phần; hãy chạy lại lệnh bất kỳ để hoàn tất.");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int Execute(ParsedArgs p)
    {
        var pos = p.Positionals;
        void Need(int n)
        {
            if (pos.Count != n) throw new UsageException($"Lệnh {p.Command} cần {n} tham số vị trí.");
        }
        string User() => Opt(p, "user") ?? throw new UsageException("Thiếu --user.");

        switch (p.Command)
        {
            case "init":
            {
                Need(1);
                var user = User();
                var pw = Opt(p, "password") ?? PromptPassword("Mật khẩu quản trị mới: ", confirm: true);
                VaultStore.Create(pos[0], user, pw);
                Console.WriteLine($"Đã tạo kho tại {pos[0]}");
                return 0;
            }
            case "add-package":
            {
                Need(2);
                var admin = OpenAdmin(p, pos[0]);
                var e = admin.AddPackage(pos[1]);
                Console.WriteLine($"Đã thêm phần mềm {e.Id} {e.Version}");
                return 0;
            }
            case "update-package":
            {
                Need(3);
                var keepOld = p.Options.ContainsKey("keep-old");
                var admin = OpenAdmin(p, pos[0]);
                var e = admin.UpdatePackage(pos[1], pos[2], keepOld);
                Console.WriteLine($"Đã cập nhật phần mềm {e.Id} {e.Version}");
                return 0;
            }
            case "remove-package":
            {
                Need(2);
                var admin = OpenAdmin(p, pos[0]);
                admin.RemovePackage(pos[1], Opt(p, "version"));
                Console.WriteLine($"Đã xóa phần mềm {pos[1]}");
                return 0;
            }
            case "add-bundle":
            {
                Need(2);
                Bundle b;
                try
                {
                    b = System.Text.Json.JsonSerializer.Deserialize<Bundle>(File.ReadAllText(pos[1], Encoding.UTF8), Json.Options)
                        ?? throw new InvalidDataException("bundle.json trống");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { throw new InvalidDataException("Không đọc được tệp bộ cài đặt: " + ex.Message); }
                catch (System.Text.Json.JsonException ex) { throw new InvalidDataException("bundle.json không hợp lệ: " + ex.Message); }
                var admin = OpenAdmin(p, pos[0]);
                var exists = admin.HasBundle(b.Id);
                if (exists) admin.UpdateBundle(b); else admin.AddBundle(b);
                Console.WriteLine($"Đã lưu bộ cài đặt {b.Name}");
                return 0;
            }
            case "remove-bundle":
            {
                Need(2);
                var admin = OpenAdmin(p, pos[0]);
                admin.RemoveBundle(pos[1]);
                Console.WriteLine($"Đã xóa bộ cài đặt {pos[1]}");
                return 0;
            }
            case "add-user":
            {
                Need(2);
                var roleText = Opt(p, "role") ?? throw new UsageException("Thiếu --role.");
                var role = roleText.ToLowerInvariant() switch
                {
                    "user" => UserRole.User,
                    "admin" => UserRole.Admin,
                    _ => throw new UsageException("--role chỉ nhận user hoặc admin.")
                };
                var admin = OpenAdmin(p, pos[0]);
                var npw = Opt(p, "new-password") ?? PromptPassword("Mật khẩu cho người dùng mới: ", confirm: false);
                admin.AddUser(pos[1], npw, role);
                Console.WriteLine($"Đã thêm người dùng {pos[1]}");
                return 0;
            }
            case "remove-user":
            {
                Need(2);
                var admin = OpenAdmin(p, pos[0]);
                admin.RemoveUser(pos[1]);
                Console.WriteLine($"Đã xóa người dùng {pos[1]}");
                return 0;
            }
            case "list":
            {
                Need(1);
                var cat = OpenSession(p, pos[0]).Catalog;
                foreach (var e in cat.Packages) Console.WriteLine($"{e.Id}\t{e.Version}\t{e.Kind}\t{e.SilentArgs}\t{e.Detect.ProductCode}\t{e.Detect.DisplayNameRegex}");
                foreach (var b in cat.Bundles ?? new()) Console.WriteLine($"bundle\t{b.Id}\t{b.Name}\t{b.Items.Count}");
                return 0;
            }
            case "import-units":
            {
                // Same as Quản trị › Đơn vị › "Nhập từ file mẫu": merged, normalised, duplicates skipped.
                Need(2);
                var admin = OpenAdmin(p, pos[0]);
                var read = Installer.Core.Scanning.UnitList.ReadCsv(pos[1]);
                var before = OpenSession(p, pos[0]).Catalog.Units ?? new List<string>();
                var units = Installer.Core.Scanning.UnitList.Merge(before, read);
                admin.UpdateUnits(units);
                Console.WriteLine($"Đã nhập {read.Count} đơn vị ({units.Count - before.Count} đơn vị mới), tổng {units.Count}");
                return 0;
            }
            case "add-driver":
            {
                // Thư mục hoặc .zip/.cab được bung vào thư mục làm việc rồi DriverCheck kiểm (WHQL hoặc chữ ký hãng).
                Need(2);
                var admin = OpenAdmin(p, pos[0]);
                var work = Path.Combine(Path.GetTempPath(), "SI_drv_" + Guid.NewGuid().ToString("N"));   // the CLI may run unelevated, so no ProgramData workspace
                try
                {
                    var d = admin.AddDriver(Installer.Core.Drivers.DriverSource.Prepare(pos[1], Path.Combine(work, "driver")));
                    Console.WriteLine($"Đã thêm driver {d.Name} ({d.PackageId})");
                    return 0;
                }
                finally { try { Directory.Delete(work, true); } catch { } }
            }
            case "show-all":
            {
                // Every package visible to unit accounts and guests (Quản trị › Phần mềm, cột "Cán bộ đơn vị" và "Khách").
                Need(1);
                var admin = OpenAdmin(p, pos[0]);
                var n = admin.SetVisibility(OpenSession(p, pos[0]).Catalog.Packages.Select(e => (e.Id, e.Version)), true, true);
                Console.WriteLine($"Đã cho cán bộ đơn vị và khách thấy {n} gói");
                return 0;
            }
            case "push-server":
            {
                Need(1);
                var server = ServerArgs(p);
                var outPw = Opt(p, "out-passwords") ?? throw new UsageException("Thiếu --out-passwords.");
                if (File.Exists(outPw)) throw new IOException(string.Format(PasswordsFileExists, outPw));
                var old = OpenSession(p, pos[0]);
                var (client, serverPw) = SignIn(server, old);
                try
                {
                    // the passwords file is written before anything is uploaded: a failed write stops the push
                    var rep = Installer.Core.Server.VaultPush.RunAsync(old, client, new Progress<string>(Console.WriteLine), default,
                        accounts => WritePasswords(outPw, accounts), serverPw).GetAwaiter().GetResult();
                    Console.WriteLine($"Đã nhập {rep.Packages} phần mềm, {rep.Blobs} gói, {rep.Docs} tài liệu, {rep.DataFiles} tệp DuLieu, {rep.Accounts.Count} tài khoản.");
                    Console.WriteLine($"Đã ghi mật khẩu tạm của {rep.Accounts.Count} tài khoản vào {outPw} — mỗi người đổi mật khẩu ở lần đăng nhập đầu. Phát xong thì xóa tệp này.");
                    Console.WriteLine("Tiếp theo: chạy push-data với cùng kho cũ để chuyển Dữ liệu tổng, danh sách chờ duyệt, Sổ sửa chữa, sổ máy quét và nhật ký.");
                }
                finally { SignOut(client); }
                return 0;
            }
            case "push-data":
            {
                Need(1);
                var server = ServerArgs(p);
                var old = OpenSession(p, pos[0]);
                var (client, _) = SignIn(server, old);
                try
                {
                    var r = Installer.Core.Server.DataPush.RunAsync(old, pos[0], client, p.Options.ContainsKey("continue"),
                        new LineProgress(), default).GetAwaiter().GetResult();
                    Console.WriteLine(string.Format(Installer.Core.Strings.ImportDone, r.Master, r.MasterBackup, r.Pending, r.Ignored, r.Removed, r.Repairs, r.ScanBook, r.Logs));
                    if (r.SkippedRows > 0) Console.WriteLine($"Bỏ qua {r.SkippedRows} dòng không đọc được hoặc máy chủ không nhận (xem các dòng \"Bỏ qua\" ở trên).");
                }
                finally { SignOut(client); }
                return 0;
            }
            case "fingerprint":
                Need(1);
                Console.WriteLine(VaultStore.Fingerprint(VaultStore.Open(pos[0]).Meta.SigningPublicKeyB64));
                return 0;
            case "export-logs":
                Need(2);
                var ses = OpenSession(p, pos[0]);
                if (!ses.IsAdmin || ses.SigningPrivateKey is null)
                    throw new NotAdminException("Chỉ quản trị viên mới được thực hiện thao tác này");
                var id = ses.Store.Meta.VaultId;
                var merged = EncryptedLog.ReadAll(Path.Combine(pos[0], "logs"), id, ses.VaultKey)
                    .Concat(EncryptedLog.ReadAll(EncryptedLog.DefaultFallbackDir(), id, ses.VaultKey)).ToList();
                CsvExporter.Export(merged, pos[1]);
                Console.WriteLine($"Đã xuất {merged.Count} dòng ra {pos[1]}");
                return 0;
            default:
                throw new UsageException($"Lệnh không hợp lệ: {p.Command}");
        }
    }

    sealed record ServerTarget(string Address, int Port, string Pin, string User);

    /// <summary>The server options of push-server and push-data, checked before any password is asked.</summary>
    private static ServerTarget ServerArgs(ParsedArgs p)
    {
        var addr = Opt(p, "server") ?? throw new UsageException("Thiếu --server.");
        var pin = Opt(p, "pin") ?? throw new UsageException("Thiếu --pin.");
        var user = Opt(p, "server-user") ?? throw new UsageException("Thiếu --server-user.");
        if (!int.TryParse(Opt(p, "port") ?? "8443", out var port)) throw new UsageException("--port phải là số.");
        return new(addr, port, pin, user);
    }

    /// <summary>Asks the server Admin's password and signs in; returns the client and that password.</summary>
    private static (Installer.Core.Server.ServerClient Client, string Password) SignIn(ServerTarget t, VaultSession old)
    {
        var pw = PromptPassword("Mật khẩu quản trị máy chủ: ", confirm: false);
        var cfg = new Installer.Core.Server.ServerConfig(new() { t.Address }, t.Port, t.Pin, old.Store.Meta.VaultId, old.Store.Meta.SigningPublicKeyB64);
        var client = Installer.Core.Server.ServerClient.Connect(cfg);
        try { client.LoginAsync(t.User, pw, Environment.MachineName, Environment.MachineName).GetAwaiter().GetResult(); }
        catch { client.Dispose(); throw; }
        return (client, pw);
    }

    /// <summary>Frees the account at once: an open session would keep the admin out of SecureInstaller for 3 more minutes.</summary>
    private static void SignOut(Installer.Core.Server.ServerClient client)
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { client.LogoutAsync(ct.Token).GetAwaiter().GetResult(); } catch (Exception) { }   // the server frees it by itself later
        finally { client.Dispose(); }
    }

    /// <summary>Prints each progress line at once, in order (Progress&lt;T&gt; would post them to the thread pool).</summary>
    sealed class LineProgress : IProgress<string> { public void Report(string value) => Console.WriteLine(value); }

    private static string? Opt(ParsedArgs p, string name) =>
        p.Options.TryGetValue(name, out var v) ? v : null;

    private static VaultAdmin OpenAdmin(ParsedArgs p, string root) => new VaultAdmin(OpenSession(p, root), path => Installer.Core.Platform.IconExtractor.FromInstaller(path));

    private static VaultSession OpenSession(ParsedArgs p, string root)
    {
        var user = Opt(p, "user") ?? throw new UsageException("Thiếu --user.");
        var pw = Opt(p, "password") ?? PromptPassword("Mật khẩu: ", confirm: false);
        var store = VaultStore.Open(root);
        return store.Unlock(user, pw, DateTimeOffset.UtcNow);
    }

    private static string PromptPassword(string prompt, bool confirm)
    {
        if (Console.IsInputRedirected)
            return Console.In.ReadLine() ?? throw new UsageException("Không đọc được mật khẩu từ stdin.");
        var a = ReadHidden(prompt);
        if (confirm && ReadHidden("Nhập lại mật khẩu: ") != a)
            throw new UsageException("Hai mật khẩu không khớp.");
        return a;
    }

    private static string ReadHidden(string prompt)
    {
        Console.Error.Write(prompt);
        var sb = new StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
            else if (k.KeyChar != '\0') sb.Append(k.KeyChar);
        }
        Console.Error.WriteLine();
        return sb.ToString();
    }
}
