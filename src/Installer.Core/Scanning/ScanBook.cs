using System.Text;
using System.Text.Json;
using Installer.Core.Crypto;
using Installer.Core.Licensing;
using Installer.Core.Model;

namespace Installer.Core.Scanning;

/// <summary>One scan, reduced to what the machine screens compare: who, when, unit and the identifiers.</summary>
public sealed record ScanBookEntry(DateTimeOffset Ts, string User, string? Unit, string Host, string? Manufacturer, string? Model,
    string? Serial, List<string> Macs, List<string> Disks)
{
    /// <summary>Log action of a line the server could not take at once: it travels in the offline log queue (Detail = this entry as JSON),
    /// and the server puts it into the book instead of the log.</summary>
    public const string LogAction = "scanbook";

    public static ScanBookEntry From(DateTimeOffset ts, string user, ScanReport r) =>
        new(ts, user, r.Unit, r.Hardware.Hostname, r.Hardware.Manufacturer, r.Hardware.Model, r.Hardware.BiosSerial,
            ScanHistory.PhysicalMacs(r.Hardware).ToList(), ScanHistory.DiskSerials(r.Hardware).ToList());

    static readonly LicenseInfo NoLicense = new("", null, LicenseChannel.Unknown, null, null, null, LicenseVerdict.Unknown, new());

    /// <summary>A history item carrying only the hardware (enough for <see cref="MachineSystemCompare.Run"/>).</summary>
    public ScanHistoryItem ToItem() => new(Ts, User, Host, Serial, new ScanReport(Ts,
        new HardwareInfo(Host, Manufacturer, Model, Serial, Disks.Select(d => new DiskInfo("", d, null)).ToList(),
            Macs.Select(m => new NicInfo("", m, null)).ToList(), new(), new()),
        new NetworkHistory(new(), false), NoLicense, NoLicense, new KeywordScanResult(new(), false, false), Unit: Unit));
}

/// <summary>
/// "Sổ máy quét": next to the full logs, every scan also writes one short line (the identifiers only), so the machine
/// screens decrypt a few bytes per scan instead of every full report. One file per machine (many clients write the
/// shared logs folder), each line AES-GCM with the vault key. Older scans are copied in once from the full logs
/// (<see cref="IsBuilt"/>). Reading and writing never throw.
/// </summary>
public static class ScanBook
{
    static string Prefix(Guid vaultId) => $"scanbook-{vaultId:N}-";
    static string Marker(string dir, Guid vaultId) => Path.Combine(dir, $"scanbook-{vaultId:N}.built");
    static string FileFor(string dir, Guid vaultId, string host) =>
        Path.Combine(dir, Prefix(vaultId) + string.Concat(host.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".enc");

    /// <summary>Appends one line; false when the folder cannot be written.</summary>
    public static bool Append(string dir, Guid vaultId, byte[] vaultKey, IEnumerable<ScanBookEntry> entries, string? fileHost = null)
    {
        try
        {
            var list = entries.ToList();
            if (list.Count == 0) return true;
            Directory.CreateDirectory(dir);
            var sb = new StringBuilder();
            foreach (var e in list)
                sb.Append(Convert.ToBase64String(KeyWrap.Wrap(JsonSerializer.SerializeToUtf8Bytes(e, Json.Options), vaultKey))).Append('\n');
            File.AppendAllText(FileFor(dir, vaultId, fileHost ?? list[0].Host), sb.ToString(), Encoding.ASCII);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Every readable line of every machine's file; damaged or foreign lines are skipped.</summary>
    public static List<ScanBookEntry> ReadAll(string dir, Guid vaultId, byte[] vaultKey)
    {
        var list = new List<ScanBookEntry>();
        try
        {
            if (!Directory.Exists(dir)) return list;
            foreach (var f in Directory.GetFiles(dir, Prefix(vaultId) + "*.enc"))
            {
                string text;
                try
                {
                    using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var sr = new StreamReader(fs, Encoding.ASCII);
                    text = sr.ReadToEnd();
                }
                catch (Exception) { continue; }
                foreach (var line in text.Split('\n'))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        if (JsonSerializer.Deserialize<ScanBookEntry>(KeyWrap.Unwrap(Convert.FromBase64String(line.Trim()), vaultKey), Json.Options) is { } e)
                            list.Add(e);
                    }
                    catch (Exception) { }
                }
            }
        }
        catch (Exception) { }
        return list;
    }

    /// <summary>The scans logged before the book existed have been copied in.</summary>
    public static bool IsBuilt(string dir, Guid vaultId) { try { return File.Exists(Marker(dir, vaultId)); } catch (Exception) { return false; } }

    public static void MarkBuilt(string dir, Guid vaultId) { try { File.WriteAllText(Marker(dir, vaultId), DateTimeOffset.Now.ToString("o")); } catch (Exception) { } }
}
