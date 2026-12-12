using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Installer.Updater.Drivers;

/// <summary>One row of a Microsoft Update Catalog search. Version null when the catalog shows "n/a".</summary>
public sealed record CatalogHit(Guid UpdateId, string Title, string Products, DateTime? Date, string? Version);

/// <summary>Reads the Microsoft Update Catalog pages (Search.aspx rows, DownloadDialog.aspx script); no network here.</summary>
public static class UpdateCatalog
{
    public const string Site = "https://www.catalog.update.microsoft.com/";
    static readonly string[] AllowedHosts = ["windowsupdate.com", "download.microsoft.com"];

    static readonly Regex Row = new(@"<tr id=""(?<id>[0-9a-fA-F-]{36})_R\d+"">(?<body>.*?)</tr>", RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex Tag = new("<[^>]*>", RegexOptions.Compiled), Space = new(@"\s+", RegexOptions.Compiled);
    static readonly Regex FirstFile = new(@"downloadInformation\[0\]\.files\[0\]\.url\s*=\s*'(?<u>[^']+)'", RegexOptions.Compiled);

    public static Uri SearchUri(string hardwareId) => new(Site + "Search.aspx?q=" + Uri.EscapeDataString(hardwareId));
    public static Uri DownloadDialogUri => new(Site + "DownloadDialog.aspx");
    public static string DownloadDialogBody(Guid id) => $$"""[{"size":0,"languages":"","uidInfo":"{{id}}","updateID":"{{id}}"}]""";

    public static List<CatalogHit> ParseSearch(string html) =>
        Row.Matches(html).Select(m =>
        {
            var id = m.Groups["id"].Value;
            var body = m.Groups["body"].Value;
            var version = Cell(body, id, 5);
            return new CatalogHit(Guid.Parse(id), Cell(body, id, 1), Cell(body, id, 2),
                DateTime.TryParseExact(Cell(body, id, 4), "M/d/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null,
                version is "" or "n/a" ? null : version);
        }).ToList();

    /// <summary>The cell's text: tags dropped, entities decoded, whitespace collapsed.</summary>
    static string Cell(string row, string id, int col)
    {
        var m = Regex.Match(row, $@"id=""{id}_C{col}_R\d+"">(?<t>.*?)</td>", RegexOptions.Singleline);
        return m.Success ? Space.Replace(WebUtility.HtmlDecode(Tag.Replace(m.Groups["t"].Value, " ")), " ").Trim() : "";
    }

    /// <summary>The catalog says it has nothing; a page with neither rows nor this marker is an error page or changed markup.</summary>
    public static bool IsNoResult(string html) => html.Contains("ctl00_catalogBody_noResultText", StringComparison.Ordinal);

    public static string? ParseDownloadUrl(string html) => FirstFile.Match(html) is { Success: true } m ? m.Groups["u"].Value : null;

    /// <summary>Only *.windowsupdate.com and *.download.microsoft.com, always over https; anything else is null.</summary>
    public static Uri? SafeDownloadUri(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.UserInfo.Length > 0) return null;
        var host = u.IdnHost.ToLowerInvariant();
        if (!AllowedHosts.Any(a => host == a || host.EndsWith("." + a, StringComparison.Ordinal))) return null;
        return new UriBuilder(u) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
    }
}
