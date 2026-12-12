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

/// <summary>Item null with no Problem = nothing new (the link served the same file again). DriftFrom = the version winget lists when
/// the file was taken on its signature only (SHA drift). Detail = the technical cause behind a Problem.</summary>
public sealed record FetchResult(WatchItem Updated, UpdateItem? Item, string? FilePath, string? Problem, string? DriftFrom = null, string? Detail = null);

/// <summary>Downloads the current version of a watched program into downloadDir\&lt;key&gt;\_moi\, checks it, and only then moves it
/// over the earlier file in downloadDir\&lt;key&gt;\ (spec §5.1): a refused file never replaces a good one. Downloaded files are only read, never run. <paramref name="index"/> is needed for winget sources.</summary>
public sealed class Fetcher(HttpClient http, string downloadDir, WingetIndex? index = null)
{
    sealed class Refused(string message, string? detail = null) : Exception(message) { public string? Detail { get; } = detail; }
    const string New = "_moi";

    /// <summary>A download failure in Vietnamese; the technical text goes to the tooltip.</summary>
    internal static string Why(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: { } c } => $"máy chủ hãng trả về lỗi {(int)c}",
        HttpRequestException { InnerException: System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.HostNotFound
            or System.Net.Sockets.SocketError.NoData } } => "không tìm thấy máy chủ hãng — kiểm tra kết nối Internet",
        HttpRequestException => "không kết nối được máy chủ hãng",
        TaskCanceledException or TimeoutException => "máy chủ hãng không trả lời (hết thời gian chờ)",
        _ => ex.Message,
    };
    sealed record Download(string Path, string? ETag, string? LastModified);

    internal static string WingetId(string source) => source["winget:".Length..];

    internal static (string Link, string? Entry) Split(string source)
    {
        var s = source["url:".Length..];
        var hash = s.LastIndexOf('#');
        return hash < 0 ? (s, null) : (s[..hash], s[(hash + 1)..]);
    }

    /// <summary>Never throws except on cancellation; a refusal or failure comes back as a Vietnamese Problem naming the file.
    /// The item's trust state (Signer, Unsigned) is never changed here: <see cref="FetchResult.Updated"/> keeps it as it was, and the
    /// observed signer is reported in <see cref="UpdateItem.Signer"/> / <see cref="UpdateItem.Unsigned"/> so the add dialog asks the
    /// user and sets it. Until then (Signer null, not Unsigned) a winget file is only taken when its SHA matches the catalog, except with
    /// <paramref name="confirming"/>: the add dialog shows the file's valid signer and keeps nothing unless the admin confirms it
    /// (Chrome's winget link usually serves a newer build than winget lists).</summary>
    public async Task<FetchResult> FetchAsync(WatchItem w, CancellationToken ct, IProgress<int>? progress = null, bool confirming = false)
    {
        try
        {
            return UpdateSources.KindOf(w.Source) switch
            {
                UpdateSourceKind.Winget => await FromWinget(w, ct, progress, confirming).ConfigureAwait(false),
                UpdateSourceKind.Url => await FromUrl(w, ct, progress).ConfigureAwait(false),
                _ => new FetchResult(w, null, w.LastFile, null),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Refused r) { return new FetchResult(w, null, null, r.Message, Detail: r.Detail); }
        catch (Exception ex) { return new FetchResult(w, null, null, $"{w.Name}: {Why(ex)}", Detail: ex.Message); }
    }

    async Task<FetchResult> FromWinget(WatchItem w, CancellationToken ct, IProgress<int>? progress, bool confirming)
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
            : await Get(w.Key, inst.Url, ct, progress).ConfigureAwait(false);
        var path = dl.Path;
        var name = Path.GetFileName(path);
        var sha = Sha(path);
        var sig = CheckSigner(w, path);
        if (sha != expected)
        {
            // SHA drift (spec §5.1): the vendor link already serves a newer build than winget lists. Only a confirmed signer
            // protects it; on a first fetch the winget SHA is the only anchor, unless the admin is about to confirm the signer.
            if (w.Unsigned || w.Signer is null && !confirming || sig is null)
                throw Refuse($"Tệp {name} sai mã SHA-256 so với danh mục winget và không có chữ ký số để xác nhận — không nhận.", path);
            var fileVersion = InstallerInfoReader.Read(path).Version;
            if (fileVersion is null || !(VersionComparer.Compare(fileVersion, v.Version) >= 0))
                throw Refuse($"Tệp {name} sai mã SHA-256 so với danh mục winget và phiên bản trong tệp ({fileVersion ?? "không đọc được"}) "
                    + $"thấp hơn bản {v.Version} — không nhận.", path);
            // winget's codes and DisplayVersion belong to its own version: a drifted file speaks for itself only
            return Done(w, dl, path, sha, sig, fileVersion, m.Publisher, null, null, null, Portable(inst)) with { DriftFrom = v.Version };
        }
        return Done(w, dl, path, sha, sig, v.Version, m.Publisher, inst.UpgradeCode, inst.ProductCode, inst.DisplayVersion, Portable(inst));
    }

    async Task<FetchResult> FromUrl(WatchItem w, CancellationToken ct, IProgress<int>? progress)
    {
        var (link, entry) = Split(w.Source);
        var dl = await Get(w.Key, link, ct, progress).ConfigureAwait(false);
        var path = entry is null ? dl.Path : ExtractEntry(dl.Path, entry);
        var sha = Sha(path);
        if (sha == w.LastSha256 && w.LastVersion is not null && File.Exists(w.LastFile))
        {
            var same = w with { ETag = dl.ETag, LastModified = dl.LastModified, Length = new FileInfo(dl.Path).Length };
            try { Directory.Delete(Path.Combine(downloadDir, Safe(w.Key), New), true); } catch { }   // the copy kept earlier is the same file
            return new FetchResult(same, null, w.LastFile, null);
        }
        var sig = CheckSigner(w, path);
        var version = InstallerInfoReader.Read(path).Version
            ?? throw Refuse($"Không đọc được phiên bản trong tệp {Path.GetFileName(path)} — không nhận.", path);
        return Done(w, dl, path, sha, sig, version, null, null, null, null);
    }

    FetchResult Done(WatchItem w, Download dl, string path, string sha, SignerInfo? sig, string version, string? publisher,
        string? wingetUpgradeCode, string? wingetProductCode, string? display, bool portable = false)
    {
        var info = InstallerInfoReader.Read(path);
        var msi = Path.GetExtension(path).Equals(".msi", StringComparison.OrdinalIgnoreCase);
        var item = new UpdateItem(w.Key, w.Source, w.Name, publisher, version, Path.GetFileName(path), sha, sig?.Name, sig is null,
            portable ? UpdateImporter.Portable : InstallerKindDetector.Detect(path).ToString(), info.ProductCode ?? wingetProductCode,
            (msi ? InstallerInfoReader.ReadUpgradeCode(path) : null) ?? wingetUpgradeCode, display);
        var length = new FileInfo(dl.Path).Length;
        // checked: now it may replace the earlier file
        // the zip first: if moving the entry then fails, no new entry bytes sit under the old SHA
        if (dl.Path != path) Commit(w, dl.Path);
        var final = Commit(w, path);
        var updated = w with
        {
            LastVersion = version, LastSha256 = sha, LastFile = final,
            ETag = dl.ETag, LastModified = dl.LastModified, Length = length, LastItem = item,
        };
        return new FetchResult(updated, item, final, null);
    }

    /// <summary>Moves a checked file from &lt;key&gt;\_moi\ to the same place under &lt;key&gt;\; a file already there (reused) stays.</summary>
    string Commit(WatchItem w, string path)
    {
        var dir = Path.Combine(downloadDir, Safe(w.Key));
        var tmp = Path.Combine(dir, New) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(tmp, StringComparison.OrdinalIgnoreCase)) return path;
        var final = Path.Combine(dir, path[tmp.Length..]);
        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        File.Move(path, final, true);
        return final;
    }

    /// <summary>A file of a signed item must carry a valid signature of the same signer. Without a confirmed signer yet
    /// (first download), any valid signature or none passes and is only reported. Returns the valid signature seen, if any.</summary>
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

    static bool Portable(WingetInstaller i) => string.Equals(i.Type, "portable", StringComparison.OrdinalIgnoreCase);

    static Refused Refuse(string message, string path)
    {
        try { File.Delete(path); } catch { }
        return new Refused(message);
    }

    const long MaxEntry = 4L << 30;

    /// <summary>Only the chosen entry is extracted, into an "entry" subfolder (never over the zip); a path leaving the zip root,
    /// a missing entry or one declared over 4 GB is refused.</summary>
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
            if (e.Length > MaxEntry) throw Refuse($"Tệp {entry} trong {zipName} lớn quá 4 GB — không nhận.", zipPath);
            var dir = Path.Combine(Path.GetDirectoryName(zipPath)!, "entry");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, Path.GetFileName(norm));
            e.ExtractToFile(target, true);
            return target;
        }
    }

    /// <summary>Downloads url into downloadDir\&lt;key&gt;\_moi\ (resumable, same as a watched program); the caller checks the file.</summary>
    internal async Task<string> GetFileAsync(string key, string url, CancellationToken ct) => (await Get(key, url, ct, null).ConfigureAwait(false)).Path;

    /// <summary>GET into &lt;name&gt;.part; a later call resumes it with Range + If-Range (the validator of the response that
    /// started the .part, kept in .part.tag). Without a validator, or when the server's answer does not continue exactly where the
    /// .part ends, the download starts again, so bytes of two different files are never joined. The .part is kept when the stream drops.</summary>
    async Task<Download> Get(string key, string url, CancellationToken ct, IProgress<int>? progress)
    {
        var dir = Path.Combine(downloadDir, Safe(key));
        Directory.CreateDirectory(dir);
        var name = NameOf(url);
        var part = Path.Combine(dir, name + ".part");
        var tag = part + ".tag";
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var have = File.Exists(part) ? new FileInfo(part).Length : 0;
                var validator = have > 0 && File.Exists(tag) ? File.ReadAllText(tag) : "";
                if (validator == "") have = 0;
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (have > 0)
                {
                    req.Headers.Range = new RangeHeaderValue(have, null);
                    req.Headers.TryAddWithoutValidation("If-Range", validator);
                }
                using var r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (r.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && attempt == 0) { Drop(part, tag); continue; }
                r.EnsureSuccessStatusCode();
                var seen = r.Headers.ETag?.ToString() ?? r.Content.Headers.LastModified?.ToString("R") ?? "";
                long? total;
                if (r.StatusCode == HttpStatusCode.PartialContent)
                {
                    // A 206 must continue this very file at this very byte; anything else means start again.
                    if (have == 0 || r.Content.Headers.ContentRange?.From != have || seen != validator)
                    {
                        if (attempt > 0) throw new IOException("máy chủ trả sai phần tệp");
                        Drop(part, tag);
                        continue;
                    }
                    total = r.Content.Headers.ContentRange.Length;
                }
                else
                {
                    have = 0;   // 200: the server sent everything again (or the file changed)
                    total = r.Content.Headers.ContentLength;
                    if (seen != "") File.WriteAllText(tag, seen); else if (File.Exists(tag)) File.Delete(tag);
                }
                await using (var src = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var dst = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buf = new byte[81920];
                    for (int n; (n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0;)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                        if (total is > 0) progress?.Report((int)(dst.Length * 100 / total.Value));
                    }
                }
                var got = new FileInfo(part).Length;
                if (total is { } t && got != t)
                {
                    if (got > t) Drop(part, tag);
                    throw new IOException($"nhận {got} / {t} byte");   // short: the next call resumes
                }
                // The server's own file name when it gives one (links like .../download?id=1); only the bare name is kept.
                var served = Clean(r.Content.Headers.ContentDisposition?.FileNameStar ?? r.Content.Headers.ContentDisposition?.FileName);
                if (served is not null) name = served;
                if (Path.GetExtension(name).Length == 0)
                    name += InstallerKindDetector.Detect(part) switch { Core.Model.InstallerKind.Msi => ".msi", Core.Model.InstallerKind.Zip => ".zip", _ => ".exe" };
                var path = Path.Combine(dir, New, name);   // checked there before it may replace the earlier file
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Move(part, path, true);
                if (File.Exists(tag)) File.Delete(tag);
                return new Download(path, r.Headers.ETag?.ToString(), r.Content.Headers.LastModified?.ToString("R"));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new Refused($"Không tải được {name}: {Why(ex)}", ex.Message);
        }
    }

    static void Drop(string part, string tag)
    {
        File.Delete(part);
        File.Delete(tag);
    }

    static string NameOf(string url) =>
        Clean(Uri.TryCreate(url, UriKind.Absolute, out var u) ? Uri.UnescapeDataString(u.AbsolutePath.Split('/')[^1]) : null) ?? "setup";

    static string? Clean(string? name)
    {
        name = Path.GetFileName(name?.Trim().Trim('"') ?? "");
        if (name is "" or "." or "..") return null;
        return string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    }

    internal static string Safe(string key)
    {
        // Windows drops trailing dots and spaces ("foo." is "foo"); "." / ".." would leave the download folder
        var s = string.Concat(key.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        if (s.Trim('.', ' ').Length == 0) return "_" + key.Length;
        // the staging folders of the add dialog and of a download are never a program's folder
        return s.Equals(ViewModels.AddWatchViewModel.StagingDir, StringComparison.OrdinalIgnoreCase) || s.Equals(New, StringComparison.OrdinalIgnoreCase) ? "_" + s : s;
    }

    static string Sha(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }
}
