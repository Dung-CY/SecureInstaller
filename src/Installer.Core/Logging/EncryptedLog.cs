using System.Text;
using System.Text.Json;
using Installer.Core.Crypto;
using Installer.Core.Model;
using Installer.Core.Platform;

namespace Installer.Core.Logging;

public sealed class EncryptedLog
{
    private readonly string _root;
    private readonly Guid _vaultId;
    private readonly byte[] _vk;
    private readonly string _fallback;
    private readonly object _lock = new();

    public string ActiveDir { get; private set; }

    public static string DefaultFallbackDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller", "logs");

    // vaultReadOnly is kept for call-site compatibility; logging now follows the logs folder's own writability
    // (server share with a writable "logs" subfolder keeps logs central even when the vault is read-only).
    public EncryptedLog(string vaultRoot, Guid vaultId, byte[] vaultKey, bool vaultReadOnly, string? fallbackDir = null)
    {
        _root = vaultRoot;
        _vaultId = vaultId;
        _vk = vaultKey;
        _fallback = fallbackDir ?? DefaultFallbackDir();
        // Try the vault's logs folder first; Append falls back to the local protected dir if it is not writable.
        ActiveDir = Path.Combine(vaultRoot, "logs");
    }

    /// <summary>Every entry of this PC is in the vault's own logs folder, none waits in this PC's fallback folder.</summary>
    public bool Delivered
    {
        get
        {
            try
            {
                lock (_lock)
                    return !string.Equals(ActiveDir, _fallback, StringComparison.OrdinalIgnoreCase)
                        && !(Directory.Exists(_fallback) && Directory.EnumerateFiles(_fallback, $"{_vaultId:N}-*").Any());
            }
            catch (Exception) { return false; }
        }
    }

    private static string FileName(Guid vaultId, LogEntry e)
    {
        var host = e.Hostname ?? "";
        foreach (var c in Path.GetInvalidFileNameChars()) host = host.Replace(c, '_');
        return $"{vaultId:N}-{e.Ts.ToLocalTime():yyyyMMdd}-{host}.log.enc";
    }

    private static byte[] Line(LogEntry e, byte[] vk) => Encoding.ASCII.GetBytes(Convert.ToBase64String(PackageCrypto.EncryptBytes(
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(e, Json.Options)), vk)) + "\n");

    /// <summary>One entry into exactly this folder: throws instead of falling back to this PC's own folder.</summary>
    public static void Write(string dir, Guid vaultId, byte[] vaultKey, LogEntry e)
    {
        Directory.CreateDirectory(dir);
        AppendBytes(Path.Combine(dir, FileName(vaultId, e)), Line(e, vaultKey));
    }

    public void Append(LogEntry e)
    {
        try
        {
            lock (_lock)
            {
                var bytes = Line(e, _vk);
                var name = FileName(_vaultId, e);
                try { WriteTo(ActiveDir, name, bytes); return; }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("Log write failed: " + ex.Message);
                    if (string.Equals(ActiveDir, _fallback, StringComparison.OrdinalIgnoreCase)) return;
                    ActiveDir = _fallback;
                }
                WriteTo(ActiveDir, name, bytes);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Log append failed: " + ex.Message);
        }
    }

    private void WriteTo(string dir, string name, byte[] bytes)
    {
        if (string.Equals(dir, _fallback, StringComparison.OrdinalIgnoreCase))
            SecureDirectory.CreateProtected(dir, SecureDirectory.IsElevated());
        else Directory.CreateDirectory(dir);
        AppendBytes(Path.Combine(dir, name), bytes);
    }

    // Every append of this process takes turns: the file is opened for one writer.
    private static readonly object AppendLock = new();

    // Appends bytes, isolating any torn last line (no trailing '\n') left by an unplug.
    private static void AppendBytes(string path, byte[] bytes)
    {
        lock (AppendLock)
        {
            using var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            var buf = bytes;
            if (fs.Length > 0)
            {
                fs.Seek(-1, SeekOrigin.End);
                var last = fs.ReadByte();
                if (last != '\n')
                {
                    buf = new byte[bytes.Length + 1];
                    buf[0] = (byte)'\n';
                    Buffer.BlockCopy(bytes, 0, buf, 1, bytes.Length);
                }
            }
            fs.Seek(0, SeekOrigin.End);
            fs.Write(buf, 0, buf.Length);
            fs.Flush(true);
        }
    }

    public int SyncFallbackIntoVault()
    {
        try
        {
            if (!Directory.Exists(_fallback)) return 0;
            var dest = Path.Combine(_root, "logs");
            Directory.CreateDirectory(dest);
            int n = 0;
            foreach (var src in Directory.GetFiles(_fallback, $"{_vaultId:N}-*"))
            {
                try
                {
                    lock (_lock)
                    {
                        var target = Path.Combine(dest, Path.GetFileName(src));
                        if (File.Exists(target))
                        {
                            var data = File.ReadAllBytes(src);
                            if (data.Length > 0 && data[^1] != (byte)'\n')
                                data = data.Concat(new[] { (byte)'\n' }).ToArray();
                            AppendBytes(target, data);
                            File.Delete(src);
                        }
                        else File.Move(src, target);
                        n++;
                    }
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Log sync failed: " + ex.Message); }
            }
            return n;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Log sync failed: " + ex.Message);
            return 0;
        }
    }

    public static IEnumerable<LogEntry> ReadAll(string dir, Guid vaultId, byte[] vaultKey)
    {
        if (!Directory.Exists(dir)) yield break;
        var files = Directory.GetFiles(dir, $"{vaultId:N}-*")
            .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();
        foreach (var f in files)
        {
            string[] lines;
            try
            {
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs, Encoding.UTF8);
                lines = sr.ReadToEnd().Split('\n');
            }
            catch { continue; }
            foreach (var l in lines)
            {
                if (string.IsNullOrWhiteSpace(l)) continue;
                LogEntry? e = null;
                try
                {
                    var plain = PackageCrypto.DecryptBytes(Convert.FromBase64String(l.Trim()), vaultKey);
                    e = JsonSerializer.Deserialize<LogEntry>(plain, Json.Options);
                }
                catch { }
                if (e != null) yield return e;
            }
        }
    }
}
