using System.Text.RegularExpressions;
using Installer.Core.Drivers;
using Installer.Core.Logging;
using Installer.Core.Model;

namespace Installer.Core.Errors;

/// <summary>Takes the machine, the people and the network out of an error text before it leaves the organisation. Two ways: names the log
/// itself knows (PCs, serials, accounts, units), and shapes (user folders, shares, addresses). Best effort, so the admin still reads the
/// result before saving it.</summary>
public sealed class Redact
{
    public const string Mask = "<đã che>";
    /// <summary>Account names that are ordinary words of an installer log: masking them says nothing and spoils the text.</summary>
    static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase) { "admin", "administrator", "user", "users", "guest", "khách", "system", "default", "public" };
    const RegexOptions O = RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Regex Word = new(@"[\p{L}\p{N}][\p{L}\p{N}_.\-]*", O);
    static readonly Regex Ip = new(@"(?<![\w.])(?:\d{1,3}\.){3}\d{1,3}(?![\w.]*\d)", O);
    static readonly (Regex Find, string Put)[] Shapes =
    {
        (new(@"((?:ComputerName|LogonUser|USERNAME|USERDOMAIN|COMPANYNAME|UserSID|UserLanguageID|ADMINISTRATOR|MachineName)\s*[=:]\s*)[^\r\n;]+", O), "$1" + Mask),
        (new(@"((?:\\|/)(?:Users|Documents and Settings)(?:\\|/))[^\\/:*?""<>|\r\n]+", O), "$1" + Mask),
        (new(@"(?<![\\\w:])\\\\(?![?.]\\)[^\\\s""'<>|]+\\[^\\\s""'<>|]+", O), @"\\" + Mask),
        (new(@"(\b[a-z][a-z0-9+.\-]*://)[^/\s""'<>]+", O), "$1" + Mask),
        (new(@"[\w.+\-]+@[\w\-]+(?:\.[\w\-]+)+", O), Mask),
        (new(@"S-1-5-21(?:-\d+)+", O), Mask),
        (new(@"\b(?:[0-9a-f]{2}[:-]){5}[0-9a-f]{2}\b", O), Mask),
        // IPv6: eight groups, or a "::"; a time (13:02:11:456) has neither
        (new(@"(?<![\w:])(?:(?:[0-9a-f]{1,4}:){7}[0-9a-f]{1,4}|(?=[0-9a-f:]*[0-9a-f])[0-9a-f:]*::[0-9a-f:]*)(?![\w:])", O), Mask),
        (new(@"(\bUSB\\VID_[0-9a-f]{4}&PID_[0-9a-f]{4}(?:&\w+)*\\)[^\s""';,]+", O), "$1" + Mask),
    };

    readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> _phrases = new();
    readonly HashSet<string> _versions = new();

    public Redact(IEnumerable<LogEntry> log, Catalog catalog)
    {
        foreach (var e in log)
        {
            Add(e.Hostname); Add(e.BiosSerial, serial: true); Add(e.Username);
            if (e.Action.StartsWith("driver-") && DriverReports.Parse(e.Detail) is { } r) { Add(r.Unit); Keep(r.Device.DriverVer); }
            Keep(e.PackageVersion); Keep(e.AppVersion);
        }
        foreach (var u in catalog.Units ?? new()) Add(u);
        foreach (var p in catalog.Packages) Keep(p.Version);
        foreach (var d in catalog.Drivers ?? new()) Keep(d.DriverVer);
    }

    void Add(string? name, bool serial = false)
    {
        if (name?.Trim() is not { Length: >= 3 } n || Common.Contains(n) || serial && !n.Any(char.IsDigit)) return;
        if (Word.Match(n).Value == n) _names.Add(n); else if (!_phrases.Contains(n)) _phrases.Add(n);
    }

    void Keep(string? text) { foreach (Match m in Ip.Matches(text ?? "")) _versions.Add(m.Value); }

    public string Text(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        foreach (var (find, put) in Shapes) text = find.Replace(text, put);
        // four numbers are an address, unless the vault knows them as a version
        text = Ip.Replace(text, m => _versions.Contains(m.Value) || m.Value.Split('.').Any(p => int.Parse(p) > 255) ? m.Value : Mask);
        foreach (var p in _phrases) text = text.Replace(p, Mask, StringComparison.OrdinalIgnoreCase);
        return Word.Replace(text, m =>
        {
            var w = m.Value.TrimEnd('.', '-', '_');
            if (_names.Contains(w)) return Mask + m.Value[w.Length..];
            var dot = w.IndexOf('.');   // PC-01.phongban.local
            return dot > 0 && _names.Contains(w[..dot]) ? Mask : m.Value;
        });
    }
}
