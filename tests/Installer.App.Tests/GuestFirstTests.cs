using System.IO;
using System.Net;
using System.Net.Http;
using Installer.App.ViewModels;
using Installer.Core;
using Installer.Core.Model;
using Installer.Core.Server;
using Installer.Core.Vault;

namespace Installer.App.Tests;

/// <summary>The program opens in guest mode (approved mockups 14a, 14b); an account signs in over it.</summary>
public class GuestFirstTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "SI_guest_" + Guid.NewGuid().ToString("N"), "Dự án 1");
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_root)!, true); } catch { } }

    /// <summary>What a login ends in here: the machine preparation, told who came in.</summary>
    static readonly Exception Stop = new InvalidOperationException("stop");

    VaultSession Created() { VaultStore.Create(_root, "admin", "pw-1234"); return VaultStore.Open(_root).Unlock("admin", "pw-1234", DateTimeOffset.UtcNow); }

    AppServices Folder(bool guest, List<string> entered)
    {
        var admin = new VaultAdmin(Created());
        if (guest) admin.SetGuest(true);
        return new AppServices(_root, guestFirst: true) { Prepare = s => { entered.Add(s.Username); throw Stop; } };
    }

    static async Task Until(Func<bool> done) { for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10); Assert.True(done()); }

    [Fact]
    public async Task A_folder_vault_with_guests_on_goes_straight_in_and_one_with_guests_off_shows_the_form()
    {
        var entered = new List<string>();
        var app = Folder(true, entered);
        await Until(() => entered.Count == 1 && app.Main.Current is LoginViewModel { IsBusy: false });
        Assert.Equal(Strings.GuestName, entered[0]);

        new VaultAdmin(VaultStore.Open(_root).Unlock("admin", "pw-1234", DateTimeOffset.UtcNow)).SetGuest(false);
        app.Logout();
        var form = Assert.IsType<LoginViewModel>(app.Main.Current);
        await Until(() => !form.IsBusy);
        Assert.Equal((1, (string?)null), (entered.Count, form.Error));
    }

    [Fact]
    public async Task The_sign_in_box_keeps_a_wrong_password_and_enters_with_the_right_one()
    {
        var entered = new List<string>();
        var app = Folder(false, entered);
        SignInViewModel? box = null;
        app.ShowDialog = vm =>
        {
            box = (SignInViewModel)vm;
            var ok = false;
            box.Close = r => ok = r;
            (box.Username, box.Password) = ("admin", "sai");
            Task.Run(() => box.ConfirmCommand.ExecuteAsync(null)).Wait();
            Assert.Equal((Strings.BadCredentials, false), (box.Error, ok));
            box.Password = "pw-1234";
            Task.Run(() => box.ConfirmCommand.ExecuteAsync(null)).Wait();
            return ok;
        };
        app.OpenLogin();
        await Until(() => entered.Count == 1 && app.Main.Current is LoginViewModel { IsBusy: false });
        Assert.Equal("admin", entered[0]);
        await app.Ending;
        Assert.Empty(new SessionLocks(_root).Active(DateTimeOffset.UtcNow));   // the failed entry freed the account
    }

    sealed class Server : HttpMessageHandler
    {
        public bool Guests = true, Down;
        public readonly List<string> Calls = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var path = r.RequestUri!.AbsolutePath;
            lock (Calls) Calls.Add(path);
            if (Down) throw new HttpRequestException("down");
            return Task.FromResult(path == "/api/login/guest" && !Guests ? new HttpResponseMessage(HttpStatusCode.Forbidden)
                : path == "/api/login/guest" ? Json(new LoginResponse("g", AccountRole.Guest, null, false))
                : path == "/api/login" ? Json(new LoginResponse("t", AccountRole.Centre, null, true))
                : path == "/api/logout" ? new HttpResponseMessage(HttpStatusCode.NoContent) : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
        static HttpResponseMessage Json<T>(T x) => new() { Content = System.Net.Http.Json.JsonContent.Create(x) };
        public int Count(string path) { lock (Calls) return Calls.Count(c => c == path); }
    }

    AppServices OnServer(Server s, Func<bool>? reachable = null)
    {
        Directory.CreateDirectory(_root);
        var cfg = new ServerConfig(new() { "127.0.0.1" }, 8443, Convert.ToBase64String(new byte[32]), Guid.NewGuid(), Convert.ToBase64String(Installer.Core.Crypto.CatalogSigner.NewKeyPair().Item2));
        File.WriteAllText(Path.Combine(_root, ServerConfig.FileName), System.Text.Json.JsonSerializer.Serialize(cfg, Json.Options));
        return new AppServices(_root, _ => reachable?.Invoke() == false ? throw new ServerUnreachableException(Strings.ServerUnreachable)
            : new ServerClient(new HttpClient(s, false) { BaseAddress = new Uri("https://may-chu/") }), Path.Combine(_root, "state"), guestFirst: true);
    }

    [Fact]
    public async Task A_server_with_guests_off_shows_the_plain_form()
    {
        var s = new Server { Guests = false };
        var form = Assert.IsType<LoginViewModel>(OnServer(s).Main.Current);
        Assert.True(form.IsBusy);                                  // the card shows from the first moment, never a form that jumps away
        await Until(() => !form.IsBusy);
        Assert.Equal((1, (string?)null, false), (s.Count("/api/login/guest"), form.Error, form.CanRetry));
    }

    [Fact]
    public async Task Try_again_after_an_unreachable_server_goes_on_as_a_guest()
    {
        var up = false;
        var s = new Server();
        var form = Assert.IsType<LoginViewModel>(OnServer(s, () => up).Main.Current);
        await Until(() => !form.IsBusy);
        Assert.Equal((Strings.ServerUnreachable, true, 0), (form.Error, form.CanRetry, s.Count("/api/login/guest")));
        up = true;
        await form.RetryCommand.ExecuteAsync(null);
        Assert.Equal(1, s.Count("/api/login/guest"));
    }

    [Fact]
    public async Task A_box_closed_before_the_answer_frees_the_account_again()
    {
        var s = new Server { Guests = false };
        var app = OnServer(s);
        await Until(() => app.Main.Current is LoginViewModel { IsBusy: false });
        app.ShowDialog = vm =>
        {
            var box = (SignInViewModel)vm;
            (box.Username, box.Password) = ("nv1", "pw");
            box.Close = _ => { };
            Task.Run(() => box.ConfirmCommand.ExecuteAsync(null)).Wait();
            return false;                                          // Esc won the race
        };
        app.OpenLogin();
        await Until(() => s.Count("/api/logout") == 1);
    }

    [Fact]
    public async Task Signing_in_over_the_guest_uses_the_session_just_opened()
    {
        var s = new Server { Guests = false };
        var app = OnServer(s);
        await Until(() => app.Main.Current is LoginViewModel { IsBusy: false });
        app.ShowDialog = vm =>
        {
            var box = (SignInViewModel)vm;
            (box.Username, box.Password) = ("nv1", "pw");
            var ok = false; box.Close = r => ok = r;
            Task.Run(() => box.ConfirmCommand.ExecuteAsync(null)).Wait();
            return ok;
        };
        app.OpenLogin();
        await Until(() => app.Main.Current is ChangePasswordViewModel { IsForced: true });
        Assert.Equal((1, 0), (s.Count("/api/login"), s.Count("/api/logout")));
    }
}
