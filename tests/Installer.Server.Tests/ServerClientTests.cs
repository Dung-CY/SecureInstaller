using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.Server.Tests;

public class ServerClientTests
{
    static X509Certificate2 SelfSigned()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=test", key, HashAlgorithmName.SHA256);
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    [Fact]
    public void Pin_matches_only_the_same_public_key()
    {
        using var a = SelfSigned();
        using var b = SelfSigned();
        var pin = CertificatePin.Of(a);
        Assert.True(CertificatePin.Matches(a, pin));
        Assert.False(CertificatePin.Matches(b, pin));
    }

    [Fact]
    public async Task Login_refusals_become_the_existing_exceptions()
    {
        var dir = Path.Combine(Path.GetTempPath(), "SI srv Dự án 1 " + Guid.NewGuid());
        try
        {
            await using var factory = TestServer.Create(dir);
            using var c = new ServerClient(factory.CreateDefaultClient());
            await Assert.ThrowsAsync<BadCredentialsException>(() => c.LoginAsync("nobody", "x", "PC", "M1"));
            await Assert.ThrowsAsync<GuestDisabledException>(() => c.GuestLoginAsync("PC", "M1"));
            await Assert.ThrowsAsync<SessionExpiredException>(() => c.HeartbeatAsync());
            for (var i = 0; i < 4; i++) await Assert.ThrowsAnyAsync<Exception>(() => c.LoginAsync("nobody", "x", "PC", "M1"));
            await Assert.ThrowsAsync<AccountLockedException>(() => c.LoginAsync("nobody", "x", "PC", "M1"));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Connect_tries_the_next_address_when_the_first_does_not_answer()
    {
        var tried = new List<string>();
        var chosen = await ServerClient.FirstAnswering(new[] { "10.0.0.1", "10.0.0.2", "10.0.0.3" },
            a => { tried.Add(a); return Task.FromResult(a == "10.0.0.2"); });
        Assert.Equal("10.0.0.2", chosen);
        Assert.Equal(new[] { "10.0.0.1", "10.0.0.2" }, tried);
        Assert.Null(await ServerClient.FirstAnswering(new[] { "a" }, _ => Task.FromResult(false)));
    }

    // A UI-like context that runs posts only on the thread that is blocked in the test: a continuation without ConfigureAwait(false) would deadlock.
    sealed class BlockedUiContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { }
    }

    [Fact]
    public void Sync_over_async_does_not_deadlock_on_a_UI_thread()
    {
        var done = Task.Run(() =>
        {
            var old = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new BlockedUiContext());
            try
            {
                return ServerClient.FirstAnswering(new[] { "a", "b" }, async a => { await Task.Delay(10).ConfigureAwait(false); return a == "b"; })
                    .GetAwaiter().GetResult();
            }
            finally { SynchronizationContext.SetSynchronizationContext(old); }
        });
        Assert.True(done.Wait(TimeSpan.FromSeconds(30)), "deadlocked");
        Assert.Equal("b", done.Result);
    }
}
