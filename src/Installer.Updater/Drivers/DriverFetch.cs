using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Installer.Core.Drivers;
using Installer.Core.Platform;
using Installer.Core.Updates;
using Installer.Updater.Watch;

namespace Installer.Updater.Drivers;

/// <summary>State: "Đã tải" | "Không tìm thấy" | "Lỗi: …". Folder and Info only when "Đã tải": the expanded, checked driver.</summary>
public sealed record DriverFetchResult(string State, string? Folder, DriverInfo? Info);

/// <summary>Finds one missing driver in the Microsoft Update Catalog, downloads its .cab into downloadDir\driver\, and keeps it only when
/// the .cab is validly signed, the expanded folder passes <see cref="DriverCheck.Check"/> and its models list the searched ID.
/// Nothing downloaded is ever run (the .cab is unpacked by Windows' expand.exe).</summary>
public sealed class DriverFetch(HttpClient http, string downloadDir, Func<string, SignerInfo?>? cabSignature = null, Func<string, CatSignature>? cat = null)
{
    public const string Found = "Đã tải", NotFound = "Không tìm thấy";
    const string Folder = "driver";
    static readonly Regex X86Only = new(@"\bx86\b", RegexOptions.IgnoreCase);

    readonly Func<string, SignerInfo?> _cabSignature = cabSignature ?? Authenticode.Read;

    /// <summary>Hardware IDs in the device's order (most specific first), then compatible IDs; the first ID with a usable hit is taken.
    /// Never throws except on cancellation.</summary>
    public async Task<DriverFetchResult> FetchAsync(DriverWantRow row, CancellationToken ct)
    {
        try
        {
            foreach (var id in row.HardwareIds.Concat(row.CompatibleIds).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var html = await http.GetStringAsync(UpdateCatalog.SearchUri(id), ct).ConfigureAwait(false);
                var hits = UpdateCatalog.ParseSearch(html).Where(Usable).ToList();
                if (hits.Count == 0) continue;
                var best = hits.FirstOrDefault(h => row.RunningVersion is { } v && h.Version == v) ?? hits.MaxBy(h => h.Date ?? DateTime.MinValue)!;
                return await Take(row, id, best, ct).ConfigureAwait(false);
            }
            return new DriverFetchResult(NotFound, null, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return new DriverFetchResult("Lỗi: " + Fetcher.Why(ex), null, null); }
    }

    /// <summary>For Windows 10/11 and not a build for ARM64 or 32-bit only.</summary>
    static bool Usable(CatalogHit h) =>
        (h.Products.Contains("Windows 10", StringComparison.OrdinalIgnoreCase) || h.Products.Contains("Windows 11", StringComparison.OrdinalIgnoreCase))
        && !h.Title.Contains("ARM64", StringComparison.OrdinalIgnoreCase)
        && !(X86Only.IsMatch(h.Title) && !h.Title.Contains("x64", StringComparison.OrdinalIgnoreCase) && !h.Title.Contains("amd64", StringComparison.OrdinalIgnoreCase));

    async Task<DriverFetchResult> Take(DriverWantRow row, string id, CatalogHit hit, CancellationToken ct)
    {
        using var post = new FormUrlEncodedContent([new("updateIDs", UpdateCatalog.DownloadDialogBody(hit.UpdateId))]);
        using var resp = await http.PostAsync(UpdateCatalog.DownloadDialogUri, post, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var link = UpdateCatalog.ParseDownloadUrl(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false))
            ?? throw new InvalidOperationException("không đọc được liên kết tải trong danh mục Microsoft");
        var uri = UpdateCatalog.SafeDownloadUri(link) ?? throw new InvalidOperationException($"liên kết tải không thuộc máy chủ Microsoft ({link})");

        var root = Path.Combine(downloadDir, Folder);
        var cab = await new Fetcher(http, root).GetFileAsync($"{row.Key}-{row.Kind}", uri.ToString(), ct).ConfigureAwait(false);
        var keyDir = Path.GetDirectoryName(Path.GetDirectoryName(cab)!)!;   // root\<key>-<kind>\_moi\x.cab → root\<key>-<kind> (a multifunction device has one row per kind)
        var files = Path.Combine(keyDir, "files");
        try
        {
            if (_cabSignature(cab) is not { Valid: true })
                throw new InvalidOperationException($"tệp {Path.GetFileName(cab)} không có chữ ký số hợp lệ");
            if (Directory.Exists(files)) Directory.Delete(files, true);
            DriverSource.Prepare(cab, files);
            var info = DriverCheck.Check(files, cat);
            if (!info.HardwareIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException($"driver tải về không có mã phần cứng {id}");
            return new DriverFetchResult(Found, files, info);
        }
        catch
        {
            try { Directory.Delete(files, true); } catch { }
            throw;
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(cab)!, true); } catch { } }
    }

    /// <summary>A fetched driver as an update-zip item: its folder zipped beside it (Kind "Driver", Source "driver:&lt;device key&gt;").</summary>
    public static (UpdateItem Item, string Path) Pack(DriverWantRow row, DriverFetchResult r)
    {
        var info = r.Info ?? throw new InvalidOperationException("driver chưa tải");
        var zip = Path.Combine(Path.GetDirectoryName(r.Folder!)!, "driver-" + Fetcher.Safe(row.Key) + ".zip");
        File.Delete(zip);
        ZipFile.CreateFromDirectory(r.Folder!, zip);
        string sha;
        using (var s = File.OpenRead(zip)) sha = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
        var version = InfFile.SplitDriverVer(info.DriverVer).Version?.ToString() ?? "1.0";
        return (new UpdateItem("driver:" + row.Key, "driver:" + row.Key, info.Name, info.Provider, version, Path.GetFileName(zip), sha,
            info.Signer, false, UpdateImporter.Driver, null, null, null), zip);
    }
}
