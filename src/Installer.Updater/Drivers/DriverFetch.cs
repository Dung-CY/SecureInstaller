using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Installer.Core.Drivers;
using Installer.Core.Platform;
using Installer.Core.Updates;
using Installer.Updater.Watch;

namespace Installer.Updater.Drivers;

/// <summary>State: "Đã tải" | "Không tìm thấy" | "Kho đã có bản mới nhất" | "Lỗi: …". Folder and Info only when "Đã tải": the expanded, checked driver.</summary>
public sealed record DriverFetchResult(string State, string? Folder, DriverInfo? Info);

/// <summary>Finds one missing driver in the Microsoft Update Catalog, downloads its .cab into downloadDir\driver\, and keeps it only when
/// the .cab is validly signed, the expanded folder passes <see cref="DriverCheck.Check"/> and its models list the searched ID.
/// Nothing downloaded is ever run (the .cab is unpacked by Windows' expand.exe).</summary>
public sealed class DriverFetch(HttpClient http, string downloadDir, Func<string, SignerInfo?>? cabSignature = null, Func<string, CatSignature>? cat = null)
{
    public const string Found = "Đã tải", NotFound = "Không tìm thấy", UpToDate = "Kho đã có bản mới nhất";
    const string Folder = "driver";
    const int MaxDownloads = 6;
    const int VaultIds = 3;   // a universal driver lists hundreds of models: its first ones are enough to find its successor
    static readonly Regex X86Only = new(@"\bx86\b", RegexOptions.IgnoreCase);

    readonly Func<string, SignerInfo?> _cabSignature = cabSignature ?? Authenticode.Read;

    /// <summary>Hardware IDs in the device's order (most specific first), then compatible IDs, never USB\Class_* ones. The usable hits of
    /// each ID are tried best first until one passes every check (x86 and x64 .cab files are separate hits that look the same).
    /// None passed = the first error. A row with Have (a vault driver) wants only a newer one. Never throws except on cancellation.</summary>
    public async Task<DriverFetchResult> FetchAsync(DriverWantRow row, CancellationToken ct)
    {
        string? error = null;
        var failed = new HashSet<Guid>();
        var downloads = 0;
        try
        {
            foreach (var id in row.HardwareIds.Concat(row.CompatibleIds).Where(i => !DriverMatcher.IsClassId(i)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(row.Have is null ? int.MaxValue : VaultIds))
            {
                var html = await http.GetStringAsync(UpdateCatalog.SearchUri(id), ct).ConfigureAwait(false);
                var rows = UpdateCatalog.ParseSearch(html);
                if (rows.Count == 0 && !UpdateCatalog.IsNoResult(html))
                {
                    error ??= "danh mục Microsoft đang lỗi hoặc đã đổi trang, không đọc được kết quả tìm — hãy thử lại sau";
                    continue;
                }
                foreach (var hit in Usable(rows, row.RunningVersion).Where(h => !failed.Contains(h.UpdateId)))
                {
                    if (++downloads > MaxDownloads) return Failed(error!);
                    try
                    {
                        var (files, info) = await Take(row, hit, ct).ConfigureAwait(false);
                        if (info.HardwareIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                        {
                            if (row.Have is null || InfFile.Newer(info.DriverVer, row.Have)) return new DriverFetchResult(Found, files, info);
                            TryDelete(files);
                            return new DriverFetchResult(UpToDate, null, null);   // hits come newest first
                        }
                        TryDelete(files);   // not marked failed: the device's next ID may be the one it lists
                        error ??= $"driver tải về không có mã phần cứng {id}";
                    }
                    catch (Exception ex) { ct.ThrowIfCancellationRequested(); failed.Add(hit.UpdateId); error ??= Fetcher.Why(ex); }
                }
            }
            return error is null ? new DriverFetchResult(NotFound, null, null) : Failed(error);
        }
        catch (Exception ex) { ct.ThrowIfCancellationRequested(); return Failed(error ?? Fetcher.Why(ex)); }
    }

    static DriverFetchResult Failed(string error) => new("Lỗi: " + error, null, null);

    /// <summary>Hits naming Windows 10/11 first, then those for an older Windows "and later"; in each group the running version, then the
    /// newest. Other Windows versions and titles of ARM64 or 32-bit builds are dropped.</summary>
    static IEnumerable<CatalogHit> Usable(IEnumerable<CatalogHit> hits, string? running) =>
        hits.Where(h => Group(h) < 2 && !Has(h.Title, "ARM64") && !(X86Only.IsMatch(h.Title) && !Has(h.Title, "x64") && !Has(h.Title, "amd64")))
            .OrderBy(Group)
            // driver rows show "n/a" as version; when known it ends the title: "Canon - Image - 3/10/2016 12:00:00 AM - 20.4.2.18"
            .ThenByDescending(h => running is { Length: > 0 } && (h.Version == running || h.Title.EndsWith(" " + running, StringComparison.Ordinal)))
            .ThenByDescending(h => h.Date);

    static int Group(CatalogHit h) => Has(h.Products, "Windows 10") || Has(h.Products, "Windows 11") ? 0 : Has(h.Products, "and later") ? 1 : 2;
    static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);
    static void TryDelete(string dir) { try { Directory.Delete(dir, true); } catch { } }

    /// <summary>Downloads one hit and checks it; throws with the reason when it is refused.</summary>
    async Task<(string Files, DriverInfo Info)> Take(DriverWantRow row, CatalogHit hit, CancellationToken ct)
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
            var driver = DriverSource.Prepare(cab, files);
            return (driver, DriverCheck.Check(driver, cat));
        }
        catch
        {
            TryDelete(files);
            throw;
        }
        finally { TryDelete(Path.GetDirectoryName(cab)!); }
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
