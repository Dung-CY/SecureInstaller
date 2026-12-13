using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core;
using Installer.Core.Drivers;
using Installer.Core.Errors;

namespace Installer.App.ViewModels;

/// <summary>Tone: ok, danger, warn or muted. Sub: the reason under the text.</summary>
public sealed record ResultRow(string Text, string Outcome, string Tone, string? Sub = null);

/// <summary>What a repair or a driver download did, row by row, and what to do next; true = "Thử lại".</summary>
public sealed partial class RepairResultViewModel : DialogViewModel
{
    private static readonly TimeSpan PrintLimit = TimeSpan.FromSeconds(60);

    private RepairResultViewModel(string title, string subtitle, IReadOnlyList<ResultRow> rows) { Title = title; Subtitle = subtitle; Rows = rows; }

    public string Title { get; }
    public string Subtitle { get; }
    public IReadOnlyList<ResultRow> Rows { get; }
    /// <summary>ok or warn.</summary>
    public string NoteTone { get; private init; } = "ok";
    public string NoteHead { get; private init; } = "";
    public string? NoteBody { get; private init; }
    /// <summary>The blue button: "In thử", "Thử lại", "Mở thư mục"; null = only "Đóng".</summary>
    public string? PrimaryText { get; private init; }
    private Func<RepairResultViewModel, Task> _primary = _ => Task.CompletedTask;
    [RelayCommand] private Task Primary() => _primary(this);

    protected override IEnumerable<ITickRow> Shown => Array.Empty<ITickRow>();

    /// <param name="sent">DevicesViewModel.Send's answer; null also when nothing was to be sent.</param>
    public static RepairResultViewModel ForRepair(DeviceState before, RepairResult r, bool? sent, Action<string>? print)
    {
        var now = r.After ?? before;
        var printer = before.Device.Kind == DeviceKind.Printer;
        var test = printer ? "in thử một trang" : "quét thử một trang";
        // Found is null when the repair itself could not read the device: what the page saw counts then.
        var known = (r.Found ?? before.Problems).Concat(r.After?.Problems ?? Array.Empty<DeviceProblem>()).ToList();
        var rows = r.Steps.Select(s => new ResultRow(s.Text, s.Outcome,
            s.Outcome is Strings.AdvicePaper or Strings.AdviceDisk or Strings.AdviceCable ? "warn" : s.Ok ? "ok" : "danger")).ToList();
        if (rows.Count == 0) rows.Add(new("Kiểm tra thiết bị", r.Fixed ? "Không thấy lỗi" : Strings.RepairUnreadable, r.Fixed ? "ok" : "danger"));
        var subtitle = r.Steps.Any(s => s.Text == Strings.RepairDriver && s.Outcome is Strings.DriverInstallFailed or Strings.DriverNotTaken)
            ? "Cài driver chưa thành công" : "Kết quả kiểm tra và sửa lỗi";

        var canPrint = printer && print != null && now.Queue != null;
        Task PrintTest(RepairResultViewModel vm) => vm.PrintAsync(() => print!(now.Queue!.Name));
        RepairResultViewModel Box(string tone, string head, string? body, string? primary, Func<RepairResultViewModel, Task>? act) =>
            new(before.Device.Name, subtitle, rows) { NoteTone = tone, NoteHead = head, NoteBody = body, PrimaryText = primary, _primary = act ?? (_ => Task.CompletedTask) };
        static Task Again(RepairResultViewModel vm) { vm.Close?.Invoke(true); return Task.CompletedTask; }

        if (r.Fixed)
        {
            if (r.Steps.Any(s => s.Outcome == Strings.RepairDriverReboot)) return Box("ok", $"Đã sửa xong. Hãy khởi động lại máy rồi {test}.", null, null, null);
            return Box("ok", (r.Steps.Count == 0 ? "Không thấy lỗi nào" : "Đã sửa xong") + $". Hãy {test}.", null, canPrint ? "In thử" : null, PrintTest);
        }
        if (r.Advice && r.After?.Healthy == true)
            return Box("warn", "Cần bạn làm tiếp.", $"Hãy làm theo dòng màu vàng ở trên rồi {test}.", canPrint ? "In thử" : null, PrintTest);
        if (known.Count == 0)
            return Box("warn", "Chưa kiểm tra được hết.", r.Steps.Any(s => s.Outcome == Strings.RepairDeviceGone)
                ? "Cắm lại cáp USB, bật nguồn thiết bị rồi bấm Thử lại." : "Hãy bấm Thử lại. Nếu vẫn vậy, khởi động lại máy rồi kiểm tra lại.", "Thử lại", Again);
        return Box("warn", "Chưa tự sửa được." + sent switch { true => " " + Strings.ProblemSent, false => " " + Strings.ProblemWaits, null => "" },
            r.Steps.Any(s => s.Outcome == Strings.RepairDriverReboot) ? "Hãy khởi động lại máy rồi bấm Thử lại."
                : (sent is null ? "Thử thêm: " : "Trong lúc chờ: ") + $"rút cáp USB, tắt {(printer ? "máy in" : "máy scan")} 10 giây, bật lại rồi cắm sang cổng USB khác."
                + (known.Any(p => p.Kind == ProblemKind.PrintError) ? " Sau đó in thử một trang." : ""), "Thử lại", Again);
    }

    /// <param name="open">Opens a folder in Windows.</param>
    public static RepairResultViewModel ForExport(IReadOnlyList<DriverExportResult> results, Action<string>? open)
    {
        var done = results.Count(r => r.State == DriverExportState.Done);
        var folder = Path.GetDirectoryName(results.FirstOrDefault(r => r.Folder != null)?.Folder);
        return new("Tải driver về", folder is null ? "Kết quả tải" : "Lưu trong " + folder, results.Select(r => r.State switch
        {
            DriverExportState.Done => new ResultRow(r.Name, "Đã tải", r.Note is null ? "ok" : "warn", r.Note),
            DriverExportState.Cancelled => new(r.Name, "Đã hủy", "muted"),
            _ => new(r.Name, "Chưa tải được", "danger", r.Message),
        }).ToList())
        {
            NoteTone = done == results.Count && results.All(r => r.Note is null) ? "ok" : "warn",
            NoteHead = done == 0 ? "Chưa tải được driver nào." : done == results.Count ? $"Đã tải xong {done} driver." : $"Tải được {done}/{results.Count} driver.",
            NoteBody = done == 0 ? null : "Sang máy kia, mở thư mục mang tên máy rồi bấm đúp tệp CAI-DRIVER.",
            PrimaryText = folder is null ? null : "Mở thư mục",
            _primary = vm =>
            {
                try { open?.Invoke(folder!); } catch (Exception ex) { vm.Error = ErrorText.ForUser(ex); }
                return Task.CompletedTask;
            },
        };
    }

    private async Task PrintAsync(Action print)
    {
        (Error, Status) = (null, "Đang gửi trang in thử…");
        try
        {
            await Task.Run(print).WaitAsync(PrintLimit);
            Status = "Đã gửi trang in thử tới máy in. Hãy xem tờ giấy vừa in ra.";
        }
        catch (Exception ex) { (Status, Error) = (null, ex is TimeoutException ? "Windows chưa trả lời. Hãy xem máy in có in ra trang thử không." : ErrorText.ForUser(ex)); }
    }
}
