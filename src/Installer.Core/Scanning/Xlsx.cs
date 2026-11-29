using System.IO.Compression;
using System.Xml.Linq;

namespace Installer.Core.Scanning;

/// <summary>Reads the first sheet of an .xlsx (the templates mau-day-du-lieu.xlsx / mau-don-vi.xlsx, also after Excel saves them)
/// as rows of text, so an admin can import the template without saving it as CSV first.</summary>
internal static class Xlsx
{
    static readonly XNamespace M = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    static readonly XNamespace Pr = "http://schemas.openxmlformats.org/package/2006/relationships";

    internal static List<string[]> Read(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        XDocument? Load(string name) => zip.GetEntry(name) is { } e ? XDocument.Load(e.Open()) : null;

        var shared = Load("xl/sharedStrings.xml")?.Root?.Elements(M + "si")
            .Select(si => string.Concat(si.Descendants(M + "t").Select(t => t.Value))).ToList() ?? new List<string>();
        // The first sheet listed in the workbook, through its relationship; sheet1.xml when that cannot be resolved.
        var sheetPath = "xl/worksheets/sheet1.xml";
        var rid = Load("xl/workbook.xml")?.Root?.Element(M + "sheets")?.Elements(M + "sheet").FirstOrDefault()?.Attribute(R + "id")?.Value;
        var target = rid is null ? null : Load("xl/_rels/workbook.xml.rels")?.Root?.Elements(Pr + "Relationship")
            .FirstOrDefault(x => x.Attribute("Id")?.Value == rid)?.Attribute("Target")?.Value;
        if (!string.IsNullOrEmpty(target)) sheetPath = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
        var sheet = Load(sheetPath) ?? throw new InvalidDataException("no sheet");

        var rows = new List<string[]>();
        foreach (var row in sheet.Descendants(M + "row"))
        {
            var cells = new SortedDictionary<int, string>();
            var next = 0;
            foreach (var c in row.Elements(M + "c"))
            {
                var col = Column(c.Attribute("r")?.Value) ?? next;
                next = col + 1;
                var v = c.Element(M + "v")?.Value ?? "";
                cells[col] = c.Attribute("t")?.Value switch
                {
                    "s" => int.TryParse(v, out var i) && i >= 0 && i < shared.Count ? shared[i] : "",
                    "inlineStr" => string.Concat(c.Descendants(M + "t").Select(t => t.Value)),
                    _ => v,
                };
            }
            if (cells.Count == 0 || cells.Values.All(string.IsNullOrWhiteSpace)) continue;
            var arr = new string[cells.Keys.Max() + 1];
            for (int i = 0; i < arr.Length; i++) arr[i] = cells.TryGetValue(i, out var s) ? s : "";
            rows.Add(arr);
        }
        return rows;
    }

    /// <summary>"D12" → 3 (0-based column).</summary>
    static int? Column(string? cellRef)
    {
        if (string.IsNullOrEmpty(cellRef)) return null;
        int n = 0, k = 0;
        for (; k < cellRef.Length && char.IsAsciiLetter(cellRef[k]); k++) n = n * 26 + (char.ToUpperInvariant(cellRef[k]) - 'A' + 1);
        return k == 0 ? null : n - 1;
    }
}
