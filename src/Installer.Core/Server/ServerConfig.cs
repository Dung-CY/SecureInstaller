using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Installer.Core.Model;
using Installer.Core.Platform;

namespace Installer.Core.Server;

/// <summary>server.json next to the exe. v1 = these fields, unsigned (the installed starting point); v2 = a <see cref="SignedJson"/>
/// holding a <see cref="ServerList"/>, exactly as the server hands it out.</summary>
public sealed record ServerConfig(List<string> Addresses, int Port, string PinSha256B64, Guid VaultId, string SigningPublicKeyB64)
{
    public const string FileName = "server.json";

    /// <summary>The test AppServices uses for server mode: a broken or incomplete file is never "server mode".</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsUsable => Addresses is { Count: > 0 } && Port > 0 && VaultId != Guid.Empty
        && !string.IsNullOrWhiteSpace(PinSha256B64) && !string.IsNullOrWhiteSpace(SigningPublicKeyB64);

    public static ServerConfig? TryLoad(string dir) => TryLoadList(Path.Combine(dir, FileName))?.Config;

    /// <summary>The file with its version: 0 for a v1 file. Null when missing, unreadable, or a v2 file whose signature does not
    /// verify with the key it carries.</summary>
    public static ServerList? TryLoadList(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty("json", out _) && !doc.RootElement.TryGetProperty("sig_b64", out _))
                return new ServerList(JsonSerializer.Deserialize<ServerConfig>(text, Json.Options)!, 0);
            return JsonSerializer.Deserialize<SignedJson>(text, Json.Options) is { Json: { } json, SigB64: { } sig }
                && JsonSerializer.Deserialize<ServerList>(json, Json.Options)?.Config?.SigningPublicKeyB64 is { } key
                ? ServerList.Open(json, sig, Convert.FromBase64String(key)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException) { return null; }
    }

    /// <summary>Replaces server.json in <paramref name="dir"/> by the server's signed list, atomically, then raises the floor.
    /// Only a list signed by the pinned key, for the same vault and key, newer than the file and not older than the floor gets in
    /// (equal to the floor is let in: another copy of the program on this machine may have taken that version first).
    /// Never throws; a refused list or a failed write is logged, the same version again is not.</summary>
    public static bool TryReplace(string dir, string json, string sigB64, byte[] anchorSpki, ClientState state,
        Action<Exception>? log = null, string? lockName = null)
    {
        try
        {
            var path = Path.Combine(dir, FileName);
            // the install of another server's file must not slip in between the check and the write
            using var held = AtomicCopy.AcquireLock(lockName, TimeSpan.FromSeconds(10)) ?? throw new TimeoutException("server.json: the install lock is busy.");
            if (TryLoadList(path) is not { } cur || !SameKey(cur.Config, anchorSpki)) throw new InvalidDataException("server.json: the installed file changed or cannot be read.");
            if (ServerList.Open(json, sigB64, anchorSpki) is not { } list || list.Config.VaultId != cur.Config.VaultId || !SameKey(list.Config, anchorSpki))
                throw new InvalidDataException("server.json: the server's list is not valid for this vault, ignored.");
            // The server only stores a list with its current pin, so another pin is a list saved before a certificate change
            // (the file was copied by hand since): taking it would lock this machine out.
            if (list.Config.PinSha256B64 != cur.Config.PinSha256B64)
                throw new InvalidDataException("server.json: the server's list carries another certificate pin (saved before a certificate change), ignored.");
            if (list.Version < Math.Max(cur.Version, state.ConfigVersion))
                throw new InvalidDataException($"server.json: the server's list {list.Version} is older than one already seen, ignored.");
            var newer = list.Version > cur.Version;
            if (newer) AtomicCopy.Write(path, JsonSerializer.SerializeToUtf8Bytes(new SignedJson(json, sigB64), Json.Options));
            if (list.Version > state.ConfigVersion)   // also for the installed version: an earlier save of the floor may have failed
            {
                state.ConfigVersion = list.Version;
                state.Save(log);
            }
            return newer;
        }
        catch (Exception ex)
        {
            try { log?.Invoke(ex); } catch { }
            return false;
        }
    }

    static bool SameKey(ServerConfig c, byte[] spki) => c.SigningPublicKeyB64 == Convert.ToBase64String(spki);
}

public static class CertificatePin
{
    public static string Of(X509Certificate2 cert) => Convert.ToBase64String(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));

    public static bool Matches(X509Certificate2 cert, string pinSha256B64) => Of(cert) == pinSha256B64;
}
