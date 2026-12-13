using Installer.Core.Platform;
using System.IO;
using System.Text.Json;
using Installer.Core.Errors;

namespace Installer.App;

/// <summary>Errors of the program on their way to "Quản trị › Lỗi". They happen before a login or while the program dies, so each waits in a
/// file on this PC and goes to the log with the next session. Bounded, and never throws: reporting an error must not cause one.</summary>
public sealed class ErrorQueue(string path)
{
    const int PerFault = 3, MaxWaiting = 50;
    const string Told = "SI.reported";

    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SecureInstaller", "loi-cho-gui.jsonl");

    /// <summary>The versions are those of the program that failed: an update may run before the entry goes.</summary>
    public sealed record Waiting(DateTimeOffset At, AppError Error, string? App = null, string? Windows = null);

    readonly object _gate = new();
    readonly Dictionary<string, int> _told = new();
    Action<Waiting>? _send;

    /// <summary>What the user sees ("màn hình Danh sách máy"); set by the app.</summary>
    public Func<string?>? Screen { get; set; }

    /// <param name="dying">The process ends with this error: only write the file, the next start sends it.</param>
    public void Add(Exception ex, string kind = "app", bool dying = false)
    {
        try
        {
            lock (_gate)
            {
                if (ex.Data.Contains(Told)) return;   // the same exception is both logged and shown
                try { ex.Data[Told] = true; } catch (Exception) { }
                if (ErrorReports.From(ex, kind, Screen?.Invoke()) is not { } e) return;
                var key = ErrorReports.KeyOf(e);
                if ((_told[key] = _told.GetValueOrDefault(key) + 1) > PerFault) return;
                if (_send is null && Read().Count >= MaxWaiting) return;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path, JsonSerializer.Serialize(new Waiting(Clock.Now, e, ErrorReports.AppVersion, ErrorReports.WindowsVersion)) + Environment.NewLine);
            }
            if (!dying) Flush();
        }
        catch (Exception) { }
    }

    /// <summary>An error the user saw only as a general sentence. Installs and drivers log their own failures.</summary>
    internal static void Shown(Exception ex)
    {
        if (ex.StackTrace is { } s && !s.Contains(" Installer.Core.Install.") && !s.Contains(" Installer.Core.Drivers.")) CrashLog.Errors?.Add(ex);
    }

    /// <summary>A session is open: what waits goes now, later errors at once. Null = the session ended.</summary>
    public void Attach(Action<Waiting>? send)
    {
        lock (_gate) _send = send;
        Flush();
    }

    void Flush() { lock (_gate) if (_send is not null) Last = Last.ContinueWith(_ => Send(), TaskScheduler.Default); }

    void Send()
    {
        try
        {
            List<Waiting> all;
            Action<Waiting>? send;
            lock (_gate)
            {
                if ((send = _send) is null || !File.Exists(path)) return;
                all = Read();
                File.Delete(path);   // first: an entry that cannot be written must not come back for ever
            }
            foreach (var w in all) send(w);   // outside the lock: a slow share must not hold up Add on the UI thread
        }
        catch (Exception) { }
    }

    /// <summary>The last hand-over; never faults.</summary>
    internal Task Last { get; private set; } = Task.CompletedTask;

    List<Waiting> Read()
    {
        if (!File.Exists(path)) return new();
        return File.ReadLines(path).Select(l => { try { return JsonSerializer.Deserialize<Waiting>(l); } catch (JsonException) { return null; } })
            .OfType<Waiting>().Where(w => w.Error is { Type: not null, Text: not null }).Take(MaxWaiting).ToList();
    }

    /// <summary>The name of a screen as the side panel or its title says it.</summary>
    internal static string? ScreenName(object? vm) => vm switch
    {
        null => null,
        ViewModels.AdminViewModel a => $"màn hình Quản trị, tab {a.TabName}",
        _ => vm.GetType().Name switch
        {
            "PackageListViewModel" => "màn hình Cài phần mềm", "DevicesViewModel" => "màn hình Máy in, máy scan", "MachinesViewModel" => "màn hình Danh sách máy",
            "DashboardViewModel" => "màn hình Tổng quan", "RepairViewModel" => "màn hình Sửa chữa, cài đặt", "ScanReportViewModel" => "màn hình Báo cáo quét",
            "LoginViewModel" => "màn hình Đăng nhập", "StartupViewModel" or "CardViewModel" => "lúc khởi động", "SessionSetupViewModel" => "màn hình nhập đơn vị",
            "QueueInstallViewModel" => "hàng đợi cài đặt", "PackageEditorViewModel" => "màn hình sửa gói phần mềm", "ChangePasswordViewModel" => "màn hình Đổi mật khẩu",
            var other => other.Replace("ViewModel", ""),
        },
    };
}
