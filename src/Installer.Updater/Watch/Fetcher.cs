using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Installer.Core;
using Installer.Core.Platform;
using Installer.Core.Updates;
using Installer.Core.Versioning;
using Installer.Updater.Winget;

namespace Installer.Updater.Watch;

/// <summary>Item null with no Problem = nothing new (the link served the same file again).</summary>
public sealed record FetchResult(WatchItem Updated, UpdateItem? Item, string? FilePath, string? Problem);

/// <summary>Downloads the current version of a watched program into downloadDir\&lt;key&gt;\ and checks it (spec §5.1).
/// Downloaded files are only read, never run. <paramref name="index"/> is needed for winget sources.</summary>
public sealed class Fetcher(HttpClient http, string downloadDir, WingetIndex? index = null)
{
    sealed class Refused(string message) : Exception(message);
    sealed record Download(string Path, string? ETag, string? LastModified);

    internal static string WingetId(string source) => source["winget:".Length..];

    internal static (string Link, string? Entry) Split(string source)
    {
        var s = source["url:".Length..];
        var hash = s.LastIndexOf('#');
        return hash < 0 ? (s, null) : (s[..hash], s[(hash + 1)..]);
    }

    /// <summary>Never throws except on cancellation; a refusal or failure comes back as a Vietnamese Problem naming the file.</summary>
    public async Task<FetchResult> FetchAsync(WatchItem w, CancellationToken ct)
    {
        try
        {
            return UpdateSources.KindOf(w.Source) switch
            {
                UpdateSourceKind.Winget => await FromWinget(w, ct).ConfigureAwait(false),
                UpdateSourceKind.Url => await FromUrl(w, ct).ConfigureAwait(false),
                _ => new FetchResult(w, null, w.LastFile, null),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Refused r) { return new FetchResult(w, null, null, r.Message); }
        catch (Exception ex) { return new FetchResult(w, null, null, $"{w.Name}: {ex.Message}"); }
    }

    async Task<FetchResult> FromWinget(WatchItem w, CancellationToken ct)
    {
        if (index is null) throw new Refused($"{w.Name}: chưa đọc được danh mục winget.");
        var versions = await index.VersionsAsync(WingetId(w.Source), ct).ConfigureAwait(false);
        if (versions.Count == 0) throw new Refused($"{w.Name}: không còn trong danh mục winget.");
        var v = versions[0];
        var m = await index.ManifestAsync(v, ct).ConfigureAwait(false);
        var inst = WingetInstaller.Pick(m) ?? throw new Refused($"{w.Name}: {Strings.UpdaterNoInstaller}");
        var expected = inst.Sha256.ToLowerInvariant();

        var dl = w.LastFile is { } last && File.Exists(last) && Sha(last) == expected
            ? new Download(last, w.ETag, w.LastModified)   // already here from an earlier run
            : await Get(w, inst.Url, ct).ConfigureAwait(false);
        var path = dl.Path;
        var name = Path.GetFileName(path);
        var sha = Sha(path);
        var sig = CheckSigner(w, path);
        string version = v.Version;
        string? display = m.DisplayVersion;
        if (sha != expected)
        {
            // SHA drift (spec §5.1): the vendor link already serves a newer build than winget lists. The signer protects it.
            if (w.Unsigned || sig is null)
                throw Refuse($"Tệp {name} sai mã SHA-256 so với danh mục winget và không có chữ ký số để xác nhận — không nhận.", path);
            var fileVersion = InstallerInfoReader.Read(path).Version;
            if (fileVersion is null || !(VersionComparer.Compare(fileVersion, v.Version) >= 0))
                throw Refuse($"Tệp {name} sai mã SHA-256 so với danh mục winget và phiên bản trong tệp ({fileVersion ?? "không đọc được"}) "
                    + $"thấp hơn bản {v.Version} — không nhận.", path);
            version = fileVersion;
            display = null;   // winget's DisplayVersion belongs to its own version
        }
        return Done(w, dl, path, sha, sig, version, m.Publisher, m.UpgradeCode, inst.ProductCode, display);
    }

    async Task<FetchResult> FromUrl(WatchItem w, CancellationToken ct)
    {
        var (link, entry) = Split(w.Source);
        var dl = await Get(w, link, ct).ConfigureAwait(false);
        var path = entry is null ? dl.Path : ExtractEntry(dl.Path, entry);
        var sha = Sha(path);
        if (sha == w.LastSha256 && w.LastVersion is not null)
            return new FetchResult(w with { ETag = dl.ETag, LastModified = dl.LastModified, Length = new FileInfo(dl.Path).Length }, null, path, null);
        var sig = CheckSigner(w, path);
        var version = InstallerInfoReader.Read(path).Version
            ?? throw Refuse($"Không đọc được phiên bản trong tệp {Path.GetFileName(path)} — không nhận.", path);
        return Done(w, dl, path, sha, sig, version, null, null, null, null);
    }

    FetchResult Done(WatchItem w, Download dl, string path, string sha, SignerInfo? sig, string version, string? publisher,
        string? wingetUpgradeCode, string? wingetProductCode, string? display)
    {
        var info = InstallerInfoReader.Read(path);
        var msi = Path.GetExtension(path).Equals(".msi", StringComparison.OrdinalIgnoreCase);
        var item = new UpdateItem(w.Key, w.Source, w.Name, publisher, version, Path.GetFileName(path), sha, sig?.Name, sig is null,
            InstallerKindDetector.Detect(path).ToString(), info.ProductCode ?? wingetProductCode,
            (msi ? InstallerInfoReader.ReadUpgradeCode(path) : null) ?? wingetUpgradeCode, display);
        var updated = w with
        {
            Signer = w.Signer ?? sig?.Name,
            Unsigned = w.Unsigned || w.Signer is null && sig is null,
            LastVersion = version, LastSha256 = sha, LastFile = path,
            ETag = dl.ETag, LastModified = dl.LastModified, Length = new FileInfo(dl.Path).Length,
        };
        return new FetchResult(updated, item, path, null);
    }

    /// <summary>A file of a signed item must carry a valid signature of the same signer. Without a confirmed signer yet
    /// (first download), any valid signature or none is taken and recorded.</summary>
    static SignerInfo? CheckSigner(WatchItem w, string path)
    {
        var name = Path.GetFileName(path);
        var sig = Authenticode.Read(path);
        if (w.Unsigned) return sig is { Valid: true } ? sig : null;
        if (sig is null)
            return w.Signer is null ? null : throw Refuse($"Tệp {name} không có chữ ký số trong khi phần mềm này có chữ ký của {w.Signer} — không nhận.", path);
        if (!sig.Valid) throw Refuse($"Tệp {name} có chữ ký số không hợp lệ ({sig.Name}) — không nhận.", path);
        if (w.Signer is not null && sig.Name != w.Signer)
            throw Refuse($"Tệp {name}: chữ ký không đúng hãng {w.Signer} (tệp do {sig.Name} ký) — không nhận.", path);
        return sig;
    }

    static Refused Refuse(string message, string path)
    {
        try { File.Delete(path); } catch { }
        return new Refused(message);
    }

    /// <summary>Only the chosen entry is extracted, next to the zip; a path leaving the zip root or a missing entry is refused.</summary>
    static string ExtractEntry(string zipPath, string entry)
    {
        var zipName = Path.GetFileName(zipPath);
        var norm = entry.Replace('\\', '/');
        if (norm.Length == 0 || norm.StartsWith('/') || norm.Contains(':') || norm.Split('/').Any(s => s == ".."))
            throw new Refused($"Tệp nén {zipName}: đường dẫn {entry} trỏ ra ngoài tệp nén — không nhận.");
        ZipArchive z;
        try { z = ZipFile.OpenRead(zipPath); }
        catch (InvalidDataException) { throw Refuse($"Tệp {zipName} không phải tệp nén đọc được — không nhận.", zipPath); }
        using (z)
        {
            var e = z.Entries.FirstOrDefault(x => x.FullName.Replace('\\', '/').Equals(norm, StringComparison.OrdinalIgnoreCase))
                ?? throw new Refused($"Tệp nén {zipName} không có tệp {entry} (hãng có thể đã đổi cấu trúc tệp nén) — không nhận.");
            var target = Path.Combine(Path.GetDirectoryName(zipPath)!, Path.GetFileName(norm));
            e.ExtractToFile(target, true);
            return target;
        }
    }

    /// <summary>GET into &lt;name&gt;.part; a later call resumes it with Range. The .part is kept when the stream drops.</summary>
    async Task<Download> Get(WatchItem w, string url, CancellationToken ct)
    {
        var dir = Path.Combine(downloadDir, Safe(w.Key));
        Directory.CreateDirectory(dir);
        var name = NameOf(url);
        var part = Path.Combine(dir, name + ".part");
        try
        {
            var have = File.Exists(part) ? new FileInfo(part).Length : 0;
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
            using var r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (r.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                File.Delete(part);
                throw new IOException("máy chủ không cho tải tiếp, hãy tải lại");
            }
            r.EnsureSuccessStatusCode();
            var append = have > 0 && r.StatusCode == HttpStatusCode.PartialContent;   // 200 = the server sent everything again
            await using (var src = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            // The server's own file name when it gives one (links like .../download?id=1); only the bare name is kept.
            var served = Clean(r.Content.Headers.ContentDisposition?.FileNameStar ?? r.Content.Headers.ContentDisposition?.FileName);
            if (served is not null) name = served;
            if (Path.GetExtension(name).Length == 0)
                name += InstallerKindDetector.Detect(part) switch { Core.Model.InstallerKind.Msi => ".msi", Core.Model.InstallerKind.Zip => ".zip", _ => ".exe" };
            var path = Path.Combine(dir, name);
            File.Move(part, path, true);
            return new Download(path, r.Headers.ETag?.ToString(), r.Content.Headers.LastModified?.ToString("R"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new Refused($"Không tải được {name}: {ex.Message}");
        }
    }

    static string NameOf(string url) =>
        Clean(Uri.TryCreate(url, UriKind.Absolute, out var u) ? Uri.UnescapeDataString(u.AbsolutePath.Split('/')[^1]) : null) ?? "setup";

    static string? Clean(string? name)
    {
        name = Path.GetFileName(name?.Trim().Trim('"') ?? "");
        if (name is "" or "." or "..") return null;
        return string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    }

    static string Safe(string key) => string.Concat(key.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    static string Sha(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }
}
