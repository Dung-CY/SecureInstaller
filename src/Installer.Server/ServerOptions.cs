namespace Installer.Server;

public sealed class ServerOptions
{
    public string DataDir { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller", "server");
    public int Port { get; set; } = 8443;
    public string? CertThumbprint { get; set; }
    public int MaxConcurrentDownloads { get; set; } = 20;
    /// <summary>Largest app release zip the server accepts.</summary>
    public long MaxAppZipBytes { get; set; } = 1L << 30;
    public bool DevHttp { get; set; }
}

/// <summary>The pin (CertificatePin.Of) of the certificate this server runs with; null in DevHttp, where no list pin is checked.</summary>
public sealed record ServerPin(string? Value)
{
    public bool Accepts(string listPin) => Value is null || Value == listPin;
}
