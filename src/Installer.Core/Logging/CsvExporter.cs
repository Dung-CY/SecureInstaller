using System.Globalization;
using System.Text;

namespace Installer.Core.Logging;

public static class CsvExporter
{
    private const string Header = "Thời gian,Người dùng,Máy,Serial BIOS,Hành động,Phần mềm,Phiên bản,Trạng thái,Mã thoát,Chi tiết";

    public static void Export(IEnumerable<LogEntry> entries, string path)
    {
        var sb = new StringBuilder(Header).Append("\r\n");
        foreach (var e in entries.OrderBy(x => x.Ts))
        {
            sb.Append(string.Join(",", new[]
            {
                S(e.Ts.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                S(e.Username), S(e.Hostname), S(e.BiosSerial), S(e.Action), S(e.PackageId), S(e.PackageVersion),
                S(e.Status), e.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "", S(e.Detail)
            })).Append("\r\n");
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    /// <summary>One row per scan, Excel columns: Người dùng, Đơn vị, Hãng máy, Số seri máy, MAC card vật lý, Seri ổ cứng.</summary>
    public static void ExportScans(IEnumerable<Scanning.ScanHistoryItem> items, string path)
    {
        var sb = new StringBuilder("Người dùng,Đơn vị,Hãng máy,Số seri máy,MAC card vật lý,Seri ổ cứng\r\n");
        foreach (var i in items.OrderBy(x => x.Ts))
            sb.Append(string.Join(",", Scanning.ScanHistory.Fields(i).Select(S))).Append("\r\n");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    /// <summary>The comparison report: STT, Đơn vị, Tên máy, Thông tin máy (đang cài), Thông tin máy (trong kho), Trạng thái, Ghi chú.</summary>
    public static void ExportMachineReport(IEnumerable<Scanning.CompareRow> rows, string path)
    {
        var sb = new StringBuilder("STT,Đơn vị,Tên máy,Hãng,Thông tin máy (đang cài),Thông tin máy (trong kho),Trạng thái,Ghi chú\r\n");
        int n = 0;
        foreach (var r in rows)
            sb.Append(string.Join(",", new[]
            {
                (++n).ToString(CultureInfo.InvariantCulture), S(r.Unit), S(r.Hostname), S(r.Maker), S(r.ScannedIds), S(r.SystemIds),
                S(Scanning.MachineSystemCompare.StatusText(r.Status)), S(r.Note),
            })).Append("\r\n");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    /// <summary>A plain table (header + rows) with the same escaping as the other exports.</summary>
    public static void ExportTable(string path, string[] header, IEnumerable<string?[]> rows)
    {
        var sb = new StringBuilder(string.Join(",", header.Select(S))).Append("\r\n");
        foreach (var r in rows) sb.Append(string.Join(",", r.Select(S))).Append("\r\n");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    private static string S(string? v)
    {
        if (string.IsNullOrEmpty(v)) return "";
        if (v[0] is '=' or '+' or '-' or '@') v = "'" + v;
        if (v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0) v = "\"" + v.Replace("\"", "\"\"") + "\"";
        return v;
    }
}
