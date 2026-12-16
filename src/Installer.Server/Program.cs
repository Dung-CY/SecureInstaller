using System.Security.Cryptography.X509Certificates;
using Installer.Core.Platform;
using Installer.Core.Server;
using Installer.Server;
using Installer.Server.Admin;
using Installer.Server.Auth;
using Installer.Server.Data;
using Installer.Server.Logging;
using Installer.Server.Machines;
using Installer.Server.Vault;

if (args.Length > 0 && args[0] == "setup") return SetupCommand.Run(args);
if (args.Length > 0 && args[0] == "client-config") return ClientConfigCommand.Run(args);
if (args.Length > 0 && args[0] == "pin") return ClientConfigCommand.Pin(args);

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService();

var options = builder.Configuration.GetSection("SecureInstaller").Get<ServerOptions>() ?? new ServerOptions();
if (options.MaxConcurrentDownloads < 1)
    throw new InvalidOperationException("SecureInstaller:MaxConcurrentDownloads phải từ 1 trở lên.");
builder.Services.AddSingleton(options);
SecureDirectory.CreateProtected(options.DataDir, SecureDirectory.IsElevated());
builder.Services.AddSingleton(new ServerDb(options.DataDir));
builder.Services.AddSingleton(new ServerVault(options.DataDir));
builder.Services.AddSingleton(new DownloadSlots(options.MaxConcurrentDownloads));
builder.Services.AddSingleton(new OpenDownloadSlots(options.MaxConcurrentDownloads));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<Accounts>();
builder.Services.AddSingleton<Sessions>();

// Tests run on an in-memory TestServer: Kestrel and the certificate are only configured for a real host.
X509Certificate2? cert = null;
if (!options.DevHttp)
{
    using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
    store.Open(OpenFlags.ReadOnly);
    cert = store.Certificates.Find(X509FindType.FindByThumbprint, options.CertThumbprint ?? "", false)
        .OfType<X509Certificate2>().FirstOrDefault()
        ?? throw new InvalidOperationException("Không tìm thấy chứng chỉ HTTPS (CertThumbprint) trong LocalMachine\\My.");
    builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(options.Port, l => l.UseHttps(cert)));
}
builder.Services.AddSingleton(new ServerPin(cert is null ? null : CertificatePin.Of(cert)));

var app = builder.Build();
app.Services.GetRequiredService<ServerDb>().EnsureSchema();

app.MapGet("/api/ping", () => Results.Ok(new { ok = true }));
app.MapAuth();
app.MapAdminUploads();
app.MapAppReleases();
app.MapClientEndpoints();
app.MapLogEndpoints();
app.MapMachineEndpoints();
app.MapPresence();
app.MapNotices();
app.MapMasterEndpoints();
app.MapAccountAdmin();
app.MapLogRead();
app.MapImportEndpoints();

app.Run();
return 0;

public partial class Program;
