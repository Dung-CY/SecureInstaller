using System.Security.Cryptography.X509Certificates;
using Installer.Server;
using Installer.Server.Data;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService();

var options = builder.Configuration.GetSection("SecureInstaller").Get<ServerOptions>() ?? new ServerOptions();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(new ServerDb(options.DataDir));

// Tests run on an in-memory TestServer: Kestrel and the certificate are only configured for a real host.
if (!options.DevHttp)
{
    builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(options.Port, l =>
    {
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly);
        var cert = store.Certificates.Find(X509FindType.FindByThumbprint, options.CertThumbprint ?? "", false)
            .OfType<X509Certificate2>().FirstOrDefault()
            ?? throw new InvalidOperationException("Không tìm thấy chứng chỉ HTTPS (CertThumbprint) trong LocalMachine My.");
        l.UseHttps(cert);
    }));
}

var app = builder.Build();
app.Services.GetRequiredService<ServerDb>().EnsureSchema();

app.MapGet("/api/ping", () => Results.Ok(new { ok = true }));

app.Run();

public partial class Program;
