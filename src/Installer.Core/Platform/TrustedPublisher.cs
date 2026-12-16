using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Installer.Core.Platform;

/// <summary>Lets Windows install a maker-signed driver without asking: the maker's certificate, read from the driver's own .cat, sits in
/// LocalMachine\TrustedPublisher for the time of the install. Added only when absent; Dispose removes it only when this added it.</summary>
public sealed class TrustedPublisher : IDisposable
{
    readonly X509Store _store;
    readonly X509Certificate2 _cert;
    bool _added;

    TrustedPublisher(X509Store store, X509Certificate2 cert, bool added) => (_store, _cert, _added) = (store, cert, added);

    /// <summary>The signer certificate of a top-level .cat of the folder with exactly this thumbprint, else null. Never throws for a file.</summary>
    public static X509Certificate2? Find(string folder, string thumbprint)
    {
        foreach (var cat in Directory.EnumerateFiles(folder, "*.cat"))
            try
            {
                using var raw = X509Certificate.CreateFromSignedFile(cat);
                var cert = new X509Certificate2(raw);
                if (cert.Thumbprint.Equals(thumbprint, StringComparison.OrdinalIgnoreCase)) return cert;
                cert.Dispose();
            }
            catch (CryptographicException) { }
        return null;
    }

    /// <summary>Null when no .cat of the folder carries that certificate. store: tests only, LocalMachine\TrustedPublisher otherwise.</summary>
    public static TrustedPublisher? Add(string folder, string thumbprint, X509Store? store = null)
    {
        if (Find(folder, thumbprint) is not { } cert) return null;
        store ??= new X509Store(StoreName.TrustedPublisher, StoreLocation.LocalMachine);
        try
        {
            store.Open(OpenFlags.ReadWrite);
            var added = store.Certificates.Find(X509FindType.FindByThumbprint, cert.Thumbprint, false).Count == 0;
            if (added) store.Add(cert);
            return new TrustedPublisher(store, cert, added);
        }
        catch
        {
            store.Close();
            cert.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        // the certificate may stay trusted; never turn a done install into a failure
        try { if (_added) _store.Remove(_cert); }
        catch (Exception) { }
        finally
        {
            _added = false;
            _store.Close();
            _cert.Dispose();
        }
    }
}
