using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Server.Vault;
using Microsoft.Extensions.Configuration;

namespace Installer.Server.Auth;

/// <summary><c>client-config --out server.json [--data dir]</c> fills VaultId and the public key of server.json (kept: Addresses, Port, Pin);
/// <c>pin --thumbprint tp</c> prints the pin of a LocalMachine\My certificate, so install-server.ps1 never re-implements SPKI.</summary>
public static class ClientConfigCommand
{
    public const string NoVault = "Máy chủ chưa có kho — hãy đẩy kho lên trước (push-server).";

    static string? Arg(string[] args, string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

    public static int Run(string[] args)
    {
        var outPath = Arg(args, "--out");
        if (outPath is null) { Console.Error.WriteLine("Dùng: client-config --out <server.json> [--data \"<thư mục>\"]"); return 2; }
        var dir = Arg(args, "--data") ?? new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true).Build().GetSection("SecureInstaller").Get<ServerOptions>()?.DataDir
            ?? new ServerOptions().DataDir;
        var vault = new ServerVault(dir);
        if (vault.VaultId is not { } id || vault.SigningPublicSpki is null) { Console.Error.WriteLine(NoVault); return 1; }
        var read = ServerConfig.TryLoadList(outPath);
        if (read?.Config is not { } old) { Console.Error.WriteLine("Không đọc được server.json cũ tại " + outPath + " (do install-server.ps1 tạo)."); return 1; }
        var cfg = old with { VaultId = id, SigningPublicKeyB64 = Convert.ToBase64String(vault.SigningPublicSpki) };
        // a signed (v2) file of this vault stays as it is: writing it back unsigned would drop its version
        if (read.Version == 0 || cfg != old) File.WriteAllText(outPath, JsonSerializer.Serialize(cfg, Json.Options));
        Console.WriteLine("Đã ghi " + outPath);
        return 0;
    }

    public static int Pin(string[] args, Func<string, X509Certificate2?>? find = null)
    {
        var tp = Arg(args, "--thumbprint");
        if (tp is null) { Console.Error.WriteLine("Dùng: pin --thumbprint <dấu vân tay>"); return 2; }
        find ??= t =>
        {
            using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadOnly);
            return store.Certificates.Find(X509FindType.FindByThumbprint, t, false).OfType<X509Certificate2>().FirstOrDefault();
        };
        var cert = find(tp);
        if (cert is null) { Console.Error.WriteLine("Không tìm thấy chứng chỉ."); return 1; }
        Console.WriteLine(CertificatePin.Of(cert));
        return 0;
    }
}
