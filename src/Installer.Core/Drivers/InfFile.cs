using System.Globalization;
using System.Text;

namespace Installer.Core.Drivers;

public record InfModel(string Name, string HardwareId, List<string> CompatibleIds);

/// <summary>Small INF reader: sections, ';' comments, quoted values, %key% from the first [Strings] section,
/// '\' line continuations. Only NTamd64 model sections are read. Include/Needs are ignored. Never throws on odd text.</summary>
public sealed class InfFile
{
    public string? Class { get; private set; }
    public string? Provider { get; private set; }
    public string? DriverVer { get; private set; }
    public string? CatalogFileAmd64 { get; private set; }
    public bool HasAmd64 { get; private set; }
    public List<InfModel> Amd64Models { get; } = new();
    public List<string> SourceFiles { get; } = new();
    /// <summary>Source file → the tag or cabinet file SourceDisksNames gives for its disk ID; absent when the disk names none.</summary>
    public Dictionary<string, string> SourceCabs { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static InfFile Parse(string text)
    {
        var sections = ReadSections(text);
        var strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var stringsName = sections.Keys.FirstOrDefault(k => k.Equals("Strings", StringComparison.OrdinalIgnoreCase))
            ?? sections.Keys.FirstOrDefault(k => k.StartsWith("Strings.", StringComparison.OrdinalIgnoreCase));
        if (stringsName is not null)
            foreach (var l in sections[stringsName])
                if (Split(l, null) is ({ } k, [var v, ..])) strings[k] = v;

        var inf = new InfFile();
        string? catalog = null, catalogAmd64 = null;
        foreach (var (k, v) in Entries(sections, "Version", strings))
        {
            var first = v.FirstOrDefault();
            switch (k.ToLowerInvariant())
            {
                case "class": inf.Class = first; break;
                case "provider": inf.Provider = first; break;
                case "driverver": inf.DriverVer = string.Join(",", v); break;
                case "catalogfile": catalog = first; break;
                case "catalogfile.ntamd64": catalogAmd64 = first; break;
            }
        }
        inf.CatalogFileAmd64 = catalogAmd64 ?? catalog;

        foreach (var l in Lines(sections, "Manufacturer"))
        {
            var v = Split(l, strings).Values;
            // "name = section, deco…"; a line without '=' names the models section itself.
            var section = v.FirstOrDefault();
            if (string.IsNullOrEmpty(section)) continue;
            foreach (var deco in v.Skip(1).Where(d => d.StartsWith("NTamd64", StringComparison.OrdinalIgnoreCase)))
            {
                inf.HasAmd64 = true;
                foreach (var (name, mv) in Entries(sections, section + "." + deco, strings))
                    if (mv.Count >= 2 && mv[1].Length > 0)
                        inf.Amd64Models.Add(new InfModel(name, mv[1], mv.Skip(2).Where(x => x.Length > 0).ToList()));
            }
        }

        // the amd64 section, when there is one, replaces the plain section
        string Amd64Or(string name) => sections.ContainsKey(name + ".amd64") ? name + ".amd64" : name;
        var cabs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // disk ID → "description, tag-or-cab, …"
        foreach (var (disk, v) in Entries(sections, Amd64Or("SourceDisksNames"), strings))
            if (v.Count > 1 && v[1].Length > 0) cabs[disk] = v[1];
        foreach (var l in Lines(sections, Amd64Or("SourceDisksFiles")))
        {
            if (Split(l, strings) is not ({ Length: > 0 } f, var v) || inf.SourceFiles.Contains(f, StringComparer.OrdinalIgnoreCase)) continue;
            inf.SourceFiles.Add(f);
            if (cabs.TryGetValue(v[0], out var cab)) inf.SourceCabs[f] = cab;
        }
        return inf;
    }

    public static (DateTime? Date, Version? Version) SplitDriverVer(string? raw)
    {
        if (raw is null) return (null, null);
        var parts = raw.Split(',', 2);
        DateTime? d = DateTime.TryParseExact(parts[0].Trim(), "M/d/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? dt : null;
        Version? v = parts.Length > 1 && Version.TryParse(parts[1].Trim(), out var ver) ? ver : null;
        return (d, v);
    }

    /// <summary>DriverVer a is newer than b: date first, then version, as Windows ranks them.</summary>
    public static bool Newer(string? a, string? b) => Comparer<(DateTime?, Version?)>.Default.Compare(SplitDriverVer(a), SplitDriverVer(b)) > 0;

    static Dictionary<string, List<string>> ReadSections(string text)
    {
        var sections = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        List<string>? current = null;
        var pending = "";
        foreach (var raw in text.Split('\n'))
        {
            var line = pending + StripComment(raw.TrimEnd('\r'));
            pending = "";
            var t = line.TrimEnd();
            if (t.EndsWith('\\')) { pending = t[..^1]; continue; }
            t = t.Trim();
            if (t.Length == 0) continue;
            if (t.StartsWith('[') && t.IndexOf(']') is var end and > 0)
            {
                var name = t[1..end].Trim();
                if (!sections.TryGetValue(name, out current)) sections[name] = current = new();
            }
            else current?.Add(t);
        }
        if (pending.Trim().Length > 0) current?.Add(pending.Trim());
        return sections;
    }

    static string StripComment(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ';' && !quoted) return line[..i];
        }
        return line;
    }

    static IEnumerable<string> Lines(Dictionary<string, List<string>> sections, string name) =>
        sections.TryGetValue(name, out var l) ? l : Enumerable.Empty<string>();

    static IEnumerable<(string Key, List<string> Values)> Entries(Dictionary<string, List<string>> sections, string name, Dictionary<string, string> strings)
    {
        foreach (var l in Lines(sections, name))
            if (Split(l, strings) is ({ } k, var v)) yield return (k, v);
    }

    /// <summary>"key = a, "b", %c%" → (key, [a, b, value of c]); Key is null when the line has no '=' outside quotes.</summary>
    static (string? Key, List<string> Values) Split(string line, Dictionary<string, string>? strings)
    {
        string? key = null;
        var values = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (quoted) sb.Append(c);
            else if (c == '=' && key is null && values.Count == 0) { key = sb.ToString().Trim(); sb.Clear(); }
            else if (c == ',') { values.Add(sb.ToString().Trim()); sb.Clear(); }
            else if (c == '%' && strings is not null && line.IndexOf('%', i + 1) is var close and > 0)
            {
                var name = line[(i + 1)..close];
                sb.Append(name.Length == 0 ? "%" : strings.TryGetValue(name, out var s) ? s : $"%{name}%");
                i = close;
            }
            else sb.Append(c);
        }
        values.Add(sb.ToString().Trim());
        return (key, values);
    }
}
