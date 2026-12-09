using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Installer.Core.Versioning;
using Microsoft.Data.Sqlite;
using YamlDotNet.Serialization;

namespace Installer.Updater.Winget;

public sealed record WingetHit(string Id, string Name, string? Publisher, string LatestVersion)
{
    /// <summary>The vendor as winget ids spell it ("Google" of Google.Chrome): the index keeps only a lower-case publisher.</summary>
    public string Vendor => Id.Split('.')[0];
}
public sealed record WingetVersion(string Id, string Version, string RelativePath, string Sha256);

/// <summary>Microsoft's winget catalog read straight from its CDN (spec §4); winget itself is never used.</summary>
public sealed class WingetIndex
{
    public const string Base = "https://cdn.winget.microsoft.com/cache/";
    static readonly IDeserializer Yaml = new DeserializerBuilder().IgnoreUnmatchedProperties().Build();

    readonly HttpClient http;
    readonly string connection;

    WingetIndex(HttpClient http, string db)
    {
        this.http = http;
        // No pooling: the file is released after each query so a later load can replace it.
        connection = new SqliteConnectionStringBuilder { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
    }

    /// <summary>Fetches source2.msix only when it changed (If-None-Match / If-Modified-Since); offline, the cached copy is used.</summary>
    public static async Task<WingetIndex> LoadAsync(HttpClient http, string cacheDir, CancellationToken ct)
    {
        Directory.CreateDirectory(cacheDir);
        var msix = Path.Combine(cacheDir, "source2.msix");
        var tags = Path.Combine(cacheDir, "source2.tags");   // line 1 ETag, line 2 Last-Modified
        var db = Path.Combine(cacheDir, "index.db");
        var tmp = msix + ".tmp";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, Base + "source2.msix");
            if (File.Exists(msix) && File.Exists(db) && File.Exists(tags))
            {
                var t = File.ReadAllLines(tags);
                if (t.Length > 0 && t[0] != "") req.Headers.TryAddWithoutValidation("If-None-Match", t[0]);
                if (t.Length > 1 && t[1] != "") req.Headers.TryAddWithoutValidation("If-Modified-Since", t[1]);
            }
            using var r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (r.StatusCode != HttpStatusCode.NotModified)
            {
                r.EnsureSuccessStatusCode();
                await using (var f = File.Create(tmp)) await r.Content.CopyToAsync(f, ct).ConfigureAwait(false);
                Extract(tmp, db);   // a broken download never replaces the cached copy
                File.Move(tmp, msix, true);
                File.WriteAllLines(tags, new[] { r.Headers.ETag?.ToString() ?? "", r.Content.Headers.LastModified?.ToString("R") ?? "" });
            }
        }
        catch (Exception ex) when ((ex is HttpRequestException or IOException or InvalidDataException
            || ex is OperationCanceledException && !ct.IsCancellationRequested) && File.Exists(msix)) { }
        finally { try { File.Delete(tmp); } catch { } }
        if (!File.Exists(db)) Extract(msix, db);
        return new WingetIndex(http, db);
    }

    static void Extract(string msix, string db)
    {
        using var z = ZipFile.OpenRead(msix);
        var e = z.GetEntry("Public/index.db") ?? throw new InvalidDataException("source2.msix không có Public/index.db");
        e.ExtractToFile(db + ".tmp", true);
        File.Move(db + ".tmp", db, true);
    }

    SqliteConnection Open()
    {
        var c = new SqliteConnection(connection);
        c.Open();
        return c;
    }

    /// <summary>By name, id, moniker, normalised name or publisher; exact names first.</summary>
    public IReadOnlyList<WingetHit> Search(string text, int max = 50)
    {
        text = text.Trim();
        if (text.Length == 0) return Array.Empty<WingetHit>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT p.id, p.name, (SELECT n.norm_publisher FROM norm_publishers2 n WHERE n.package = p.rowid LIMIT 1), p.latest_version
            FROM packages p
            WHERE p.name LIKE $q ESCAPE '\' OR p.id LIKE $q ESCAPE '\' OR p.moniker LIKE $q ESCAPE '\'
               OR p.rowid IN (SELECT package FROM norm_names2 WHERE norm_name LIKE $q ESCAPE '\')
               OR p.rowid IN (SELECT package FROM norm_publishers2 WHERE norm_publisher LIKE $q ESCAPE '\')
            ORDER BY (p.name = $t COLLATE NOCASE OR p.moniker = $t COLLATE NOCASE) DESC, length(p.name), p.name
            LIMIT $max
            """;
        cmd.Parameters.AddWithValue("$q", "%" + text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%");
        cmd.Parameters.AddWithValue("$t", text);
        cmd.Parameters.AddWithValue("$max", max);
        using var rd = cmd.ExecuteReader();
        var hits = new List<WingetHit>();
        while (rd.Read()) hits.Add(new WingetHit(rd.GetString(0), rd.GetString(1), rd.IsDBNull(2) ? null : rd.GetString(2), rd.GetString(3)));
        return hits;
    }

    public string? LatestVersion(string id) => Scalar("SELECT latest_version FROM packages WHERE id = $id", id) as string;

    object? Scalar(string sql, string id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$id", id);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    /// <summary>Every published version, newest first. Empty when the id is not in the catalog.</summary>
    public async Task<IReadOnlyList<WingetVersion>> VersionsAsync(string id, CancellationToken ct)
    {
        if (Scalar("SELECT hash FROM packages WHERE id = $id", id) is not byte[] { Length: >= 4 } hash) return Array.Empty<WingetVersion>();
        var url = $"{Base}packages/{id}/{Convert.ToHexString(hash, 0, 4).ToLowerInvariant()}/versionData.mszyml";
        var body = await http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
        var data = Yaml.Deserialize<VersionData>(Encoding.UTF8.GetString(Mszip.Decompress(body))) ?? new VersionData();
        return (data.vD ?? new())
            .Where(e => e.v is not null && e.rP is not null && e.s256H is not null)
            .Select(e => new WingetVersion(id, e.v!, e.rP!, e.s256H!))
            .OrderByDescending(e => e.Version, Comparer<string>.Create((a, b) => VersionComparer.Compare(a, b) ?? string.CompareOrdinal(a, b)))
            .ToList();
    }

    /// <summary>The manifest of one version; its SHA-256 must equal the catalog's value.</summary>
    public async Task<WingetManifest> ManifestAsync(WingetVersion v, CancellationToken ct)
    {
        var body = await http.GetByteArrayAsync(Base + v.RelativePath, ct).ConfigureAwait(false);
        if (!Convert.ToHexString(SHA256.HashData(body)).Equals(v.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Tệp mô tả {v.Id} {v.Version} trong danh mục winget sai mã SHA-256.");
        return WingetManifest.Parse(Encoding.UTF8.GetString(body), v);
    }

    sealed class VersionData { public List<VersionEntry>? vD { get; set; } }
    sealed class VersionEntry { public string? v { get; set; } public string? rP { get; set; } public string? s256H { get; set; } }
}
