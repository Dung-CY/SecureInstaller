using System.Net;
using Installer.Core.Server;
using Installer.Core.Vault;
using Xunit;

namespace Installer.Core.Tests.Server;

public class ServerClientConnectTests
{
    sealed class PingHandler(Func<HttpRequestMessage, HttpStatusCode> answer) : HttpMessageHandler
    {
        public List<string> Seen { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Seen.Add(r.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(answer(r)));
        }
    }

    static ServerConfig Cfg(params string[] addresses) => new(addresses.ToList(), 8443, "pin", Guid.NewGuid(), "key");

    [Fact]
    public async Task Connect_after_ping_sets_the_answering_address_and_can_send()
    {
        var h = new PingHandler(r => r.RequestUri!.Host == "b" ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable);
        using var c = ServerClient.Connect(Cfg("a", "b"), h, () => false);
        Assert.Equal(new Uri("https://b:8443/"), c.Http.BaseAddress);
        using var r = await c.Http.GetAsync("api/ping");   // the real client still works after the probe
        Assert.Equal("https://b:8443/api/ping", h.Seen[^1]);
    }

    [Fact]
    public void Connect_with_no_answer_throws_unreachable()
    {
        var h = new PingHandler(_ => HttpStatusCode.ServiceUnavailable);
        Assert.Throws<ServerUnreachableException>(() => ServerClient.Connect(Cfg("a"), h, () => false));
    }
}
