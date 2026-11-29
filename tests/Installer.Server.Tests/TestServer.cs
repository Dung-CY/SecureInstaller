using Microsoft.AspNetCore.Mvc.Testing;

namespace Installer.Server.Tests;

public static class TestServer
{
    public static WebApplicationFactory<Program> Create(string dataDir) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("SecureInstaller:DataDir", dataDir);
            b.UseSetting("SecureInstaller:DevHttp", "true");
        });
}
