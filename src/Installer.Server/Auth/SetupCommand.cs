using Installer.Core.Server;
using Installer.Server.Data;

namespace Installer.Server.Auth;

/// <summary><c>setup --data "dir" --admin name</c>: creates the schema and the first Admin; the password comes from stdin, twice.</summary>
public static class SetupCommand
{
    // UTF-8 stdin on purpose: the console code page would turn Vietnamese password characters into '?'.
    public static int Run(string[] args) =>
        Run(args, new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false)));

    public static int Run(string[] args, TextReader input)
    {
        string? Arg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var dir = Arg("--data"); var admin = Arg("--admin");
        if (dir is null || admin is null) { Console.Error.WriteLine("Dùng: setup --data \"<thư mục>\" --admin <tên>"); return 2; }
        var pw = input.ReadLine(); var again = input.ReadLine();
        if (string.IsNullOrEmpty(pw) || pw != again) { Console.Error.WriteLine("Mật khẩu trống hoặc hai lần nhập không khớp."); return 1; }
        var db = new ServerDb(dir);
        db.EnsureSchema();
        try { new Accounts(db).Create(admin, AccountRole.Admin, null, pw, mustChange: false); }
        catch (Microsoft.Data.Sqlite.SqliteException) { Console.Error.WriteLine("Tài khoản đã tồn tại."); return 1; }
        Console.WriteLine("Đã tạo tài khoản quản trị " + admin);
        return 0;
    }
}
