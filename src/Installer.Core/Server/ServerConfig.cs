using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Installer.Core.Model;

namespace Installer.Core.Server;

/// <summary>server.json next to the exe. Version and signature come in plan 2d.</summary>
public sealed record ServerConfig(List<string> Addresses, int Port, string PinSha256B64, Guid VaultId, string SigningPublicKeyB64)
{
    public const string FileName = "server.json";

    public static ServerConfig? TryLoad(string dir)
    {
        try
        {
            var path = Path.Combine(dir, FileName);
            return File.Exists(path) ? JsonSerializer.Deserialize<ServerConfig>(File.ReadAllText(path), Json.Options) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}

public static class CertificatePin
{
    public static string Of(X509Certificate2 cert) => Convert.ToBase64String(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));

    public static bool Matches(X509Certificate2 cert, string pinSha256B64) => Of(cert) == pinSha256B64;
}
