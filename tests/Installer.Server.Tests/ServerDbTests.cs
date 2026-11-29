using Installer.Server.Data;

namespace Installer.Server.Tests;

public class ServerDbTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "Dự án 1", Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Schema_is_created_once_and_survives_a_second_call()
    {
        var db = new ServerDb(_dir);
        db.EnsureSchema();
        db.EnsureSchema();
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE name IN ('accounts','lockouts','sessions','session_locks','logs','settings')";
        Assert.Equal(6L, cmd.ExecuteScalar());
    }

    [Fact]
    public async Task Ping_answers()
    {
        using var f = TestServer.Create(_dir);
        var body = await f.CreateClient().GetStringAsync("/api/ping");
        Assert.Contains("\"ok\":true", body);
        Assert.True(File.Exists(Path.Combine(_dir, "secureinstaller.db")));
    }
}
