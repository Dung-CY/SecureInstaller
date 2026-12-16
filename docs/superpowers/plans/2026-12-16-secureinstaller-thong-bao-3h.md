# Plan 3h — Thông báo ở góc màn hình Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Without opening SecureInstaller at Windows start, show one corner box when this PC has outdated software or an admin notice, a banner of unread notices in the program, and Quản trị › Thông báo to send, count and revoke notices (server mode only).

**Architecture:** The SYSTEM background run (plan 3f) fetches the notices of its unit from an open server endpoint, counts outdated packages with the main list's rule and writes `%ProgramData%\SecureInstaller\thong-bao.json` (users read only). A new .NET Framework 4.6.2 WPF exe `SecureInstaller.ThongBao.exe`, started by a scheduled task for the Users group at logon and every 4 h, reads that file, shows at most one corner box, writes read marks into `%ProgramData%\SecureInstaller\thong-bao-da-doc\` and exits; the next background run sends the marks. The program shows unread notices above the package list after login; the admin tab talks to admin endpoints.

**Tech Stack:** .NET 8 (Core, App WPF/MVVM, Server ASP.NET Core + SQLite), .NET Framework 4.6.2 WPF for the notifier (`Microsoft.NETFramework.ReferenceAssemblies` 1.0.3, private), xUnit.

**Spec:** `docs/superpowers/specs/2026-12-16-secureinstaller-thong-bao-design.md` (approved 2026-12-16). Mockups: `D:\SecureInstaller-3.1-anh-duyet\15-12\mau-25a…25c` (approved 2026-12-15) and `D:\SecureInstaller-3.1-anh-duyet\16-12\mau-29a…29d` (approved 2026-12-16; they replace 25d: "Thông báo" is a side-panel page for every account, not an admin tab, and the admin tabs are grouped).

## Global Constraints

- Every user-facing string is Vietnamese and copied verbatim from this list:
  - Corner box header: `SecureInstaller`. Outdated: label `Phần mềm`, title `{n} phần mềm cần cập nhật`, body `{names}. Bấm để mở SecureInstaller và cập nhật.` where names = first 3 package names joined by `, `, then ` và {n-3} phần mềm khác` when n > 3; buttons `Mở SecureInstaller`, `Để sau`.
  - Notice: label `Thông báo từ quản trị · Quan trọng` / `Thông báo từ quản trị · Thường`; title and body as sent; buttons `Xem chi tiết`, `Để sau`.
  - Banner in the program: `THÔNG BÁO TỪ QUẢN TRỊ · dd/MM/yyyy` (sent date), title, body, button `Đã đọc`.
  - Side-panel item and page `Thông báo` (badge = unread count). Every non-admin account (guests included): subtitle `Thông báo quản trị gửi tới đơn vị {unit} trong 30 ngày gần nhất. Chưa đọc nằm trên cùng.` (without a unit: `Thông báo quản trị gửi tới máy này trong 30 ngày gần nhất. Chưa đọc nằm trên cùng.`), card header `THÔNG BÁO TỪ QUẢN TRỊ · dd/MM/yyyy · QUAN TRỌNG` / `… · ĐÃ ĐỌC` / `… ` (plain when unread Thường), button `Đã đọc` on unread cards, empty text `Chưa có thông báo nào trong 30 ngày gần nhất.`
  - The same page for the server Admin (mockup 29a) is the send form + sent list; subtitle `Gửi thông báo tới máy trạm. Máy nhận ở lần chạy ngầm kế tiếp (tối đa 4 giờ) hoặc khi mở chương trình.`; fields `Tiêu đề`, `Nội dung`, `Gửi tới` (`Tất cả đơn vị` or ticked units), `Hiện từ ngày`, `Đến ngày`, `Mức` (`Quan trọng`, `Thường`); warning `Không ghi mật khẩu hay thông tin mật: máy nào trong mạng nội bộ cũng đọc được thông báo.`; buttons `Hủy`, `Gửi thông báo`, `Thu hồi`; list headers `STT`, `Đã gửi`, `Tới`, `Thời gian`, `Đã đọc` (text `{read} / {received}`), `Tới` = `Tất cả` or units joined by `, `; confirm `Thu hồi {n} thông báo? Máy trạm sẽ không hiện thông báo này nữa.`
  - Log actions: `notice-send` → `Gửi thông báo`, `notice-revoke` → `Thu hồi thông báo` (Nhật ký group "Khác").
- Title ≤ 80 chars, body ≤ 500, at most 20 active notices handed to one PC (newest first), unit names ≤ 500 chars.
- A notice is active on server-local dates From..To inclusive and for its units (null/empty = every unit; unit match case-insensitive like `UnitList`). The PC's clock never decides activity; the notifier only drops a notice whose `to` is before the local date.
- "Đã đọc" and "đã nhận" count machines (`MachineSystemCompare.Canon(ids)`), never Windows users.
- Notifier: .NET Framework 4.6.2, `asInvoker`, never references `Installer.Core`, never runs anything but `SecureInstaller.exe` in its own folder, shows text only, exits silently on any error, at most one box per run.
- Box: width 410, bottom-right of the primary screen's work area with a 12 px margin, left stripe colour amber (Phần mềm), red (Quan trọng), blue (Thường), Be Vietnam Pro, Soft UI colours of `Themes/Theme.xaml`. Thường hides after 10 s; Quan trọng stays until a button or ✕.
- Server mode only: folder (portable) mode has no Thông báo item, no banner, no task.
- Admin tab groups (mockups 29c/29d, folder and server mode): group bar `Kho phần mềm` (Phần mềm, Bộ cài đặt, Driver) · `Người dùng` (Người dùng, Đơn vị) · `Theo dõi` (Nhật ký, Lịch sử quét, Thiết bị cần xử lý, Lỗi) · `Cài đặt` (Cấu hình quét, Máy chủ); a group shows the sum of its tabs' red counts; hidden tabs (Máy chủ in folder mode) drop out of their group; tab contents unchanged.
- Program size budget 120 MB (build-portable check) still holds.
- Must run on every Windows 10 (1607+) / 11 edition.
- UI: real rendered screens are approved before any test build (CLAUDE.md).

## Review Focus

- A unit typed in another spelling ("lamthao" vs "LamThao") must still receive the unit's notices — server match is case-insensitive (Task 2 test).
- A PC whose clock is days off must neither show expired notices nor hide current ones — server dates decide (Task 2 test), the notifier only drops `to < today` (Task 4 test).
- A missing, half-written or garbage `thong-bao.json` must make the notifier exit without a box or crash dialog (Task 4 test).
- Two Windows users on one PC: a notice read by one is read for the PC; the once-a-day outdated box is per user (Task 4 test).
- An old server without the endpoints (404) must not break the background run or the login (Task 3 and Task 6 tests).

---

### Task 1: Core — notice model, file format, outdated list

**Files:**
- Create: `src/Installer.Core/Notices/Notice.cs`, `src/Installer.Core/Notices/NoticeFile.cs`, `src/Installer.Core/Notices/Outdated.cs`
- Modify: `src/Installer.Core/Server/BackgroundRun.cs` (`BackgroundSettings.Stored` gains `List<PackageEntry>? Packages`)
- Test: `tests/Installer.Core.Tests/NoticeTests.cs`

**Interfaces:**
- Produces: `record Notice(string Id, string Title, string Body, bool Important, DateOnly From, DateOnly To, List<string>? Units, DateTimeOffset SentAt, string SentBy)`; `record NoticeDraft(string Title, string Body, bool Important, DateOnly From, DateOnly To, List<string>? Units)` with `static string? Check(NoticeDraft d)` (null = ok, else a Vietnamese reason: empty title, over 80/500, To < From); `record NoticeAdminRow(Notice Notice, int Received, int Read)`; `record NoticeRead(string Ids, List<string> Notices)`.
- Produces: `NoticeFile` with `const string FileName = "thong-bao.json", MarksDir = "thong-bao-da-doc"`, `static void Write(string dir, IReadOnlyList<(string Name, string Version)> updates, IReadOnlyList<Notice> notices)` writing exactly `{"at":"<ISO>","updates":[{"name":"…","version":"…"}],"notices":[{"id":"…","title":"…","body":"…","important":true,"to":"yyyy-MM-dd","sent":"yyyy-MM-dd"}]}` (property names fixed: the notifier reads them with `DataContractJsonSerializer`), atomic (`AtomicCopy.Write`), file ACL SYSTEM + Administrators full, Users read; and `static void EnsureMarksDir(string dir)` (Users may create files and read, SYSTEM/Administrators full); `static IReadOnlyList<string> ReadMarks(string dir)` = ids of `<id>.doc` files.
- Produces: `Outdated.List(IEnumerable<PackageEntry> packages, Func<PackageEntry, IReadOnlyList<InstalledApp>> find) -> List<(string Name, string Version)>`: non-hidden packages, newest version per Id, kept when `UpdateSources.Effective(p, VersionComparer.Check(find(p), p.Version).Status) == VersionStatus.Older`, sorted by name.
- Produces: `BackgroundSettings.Packages()` returning the stored stripped packages (`KeyB64 = ""`, `DocsKeyB64 = null`, `Scripts = null`, `IconPngB64 = null`), saved by the existing `Save(Catalog)`.

- [ ] **Step 1: Failing tests:** `Draft_check_refuses_empty_long_and_reversed`; `File_has_the_fixed_shape` (parse the written JSON with `JsonDocument`, assert the property names and `"to":"2026-12-20"`); `Outdated_keeps_newest_older_only_and_skips_hidden_and_pinned` (pinned/external never listed); `Background_settings_keep_packages_without_keys` (stored bytes decrypted contain no original `KeyB64` value).
- [ ] **Step 2:** Run `dotnet test tests/Installer.Core.Tests --filter NoticeTests` → FAIL.
- [ ] **Step 3:** Implement. ACL with `FileSecurity`/`DirectorySecurity` like `SecureDirectory`; ACL failures are swallowed (the file still gets written).
- [ ] **Step 4:** Tests pass.
- [ ] **Step 5:** Commit `feat: notice model, thong-bao.json and the outdated list`.

### Task 2: Server — notice tables and endpoints

**Files:**
- Create: `src/Installer.Server/Machines/NoticeEndpoints.cs`
- Modify: `src/Installer.Server/Data/ServerDb.cs` (tables), `src/Installer.Server/Program.cs` (`app.MapNotices();`)
- Test: `tests/Installer.Server.Tests/NoticeEndpointsTests.cs`

**Interfaces:**
- Consumes: Task 1 records.
- Produces: tables `notices(id TEXT PRIMARY KEY, json TEXT)`, `notice_seen(id TEXT, machine TEXT, read INT, PRIMARY KEY(id, machine))`.
- Produces (open, like `/api/presence`): `GET /api/notices?unit=&ids=&days=` → `Notice[]` for that unit, newest first, max 20: `days` absent/0 = active today (From ≤ today ≤ To); `days=30` = From ≤ today and To ≥ today − 30 (the Thông báo page); records (id, machine) as received only for active ones. `POST /api/notices/read` body `NoticeRead` (≤ 50 ids) → 204; unknown ids ignored. Bad ids/oversized → 400.
- Produces (admin, `MapAdmin()`): `GET /api/admin/notices` → `NoticeAdminRow[]` newest first; `POST /api/admin/notices` body `NoticeDraft` → `Notice` (server sets Id = new Guid "N", SentAt = now, SentBy = session user; `NoticeDraft.Check` must pass, else 400); `DELETE /api/admin/notices/{id}` → 204/404 (deletes its seen rows too). Each POST also deletes notices whose To is more than 90 days ago.

- [ ] **Step 1: Failing tests:** `Unit_match_ignores_case` ("lamthao" gets a "LamThao" notice; "HoaBinh" does not); `Only_active_dates_by_server_clock` (fake `TimeProvider`; From/To inclusive); `Days_30_adds_recently_ended`; `All_units_when_units_empty`; `Received_and_read_count_machines_once` (same ids twice → 1); `Non_admin_cannot_send` (403); `Revoke_removes_notice_and_counts`; `Bad_draft_is_400`.
- [ ] **Step 2–4:** red → implement following `PresenceEndpoints` / `AccountAdminEndpoints` → green (`dotnet test tests/Installer.Server.Tests --filter NoticeEndpointsTests`).
- [ ] **Step 5:** Commit `feat: server notices (open read for PCs, admin send/list/revoke)`.

### Task 3: Core — background job and client calls

**Files:**
- Modify: `src/Installer.Core/Server/ServerClient.cs`, `src/Installer.Core/Server/BackgroundRun.cs`, `src/Installer.App/Background.cs` (pass the finder)
- Test: `tests/Installer.Core.Tests/BackgroundRunTests.cs`

**Interfaces:**
- Produces: `ServerClient.GetNoticesAsync(string? unit, string ids, int days, CancellationToken ct) -> Task<Notice[]>` (404 → empty array), `SendNoticeReadAsync(NoticeRead r)`, `ListNoticesAsync() -> Task<NoticeAdminRow[]>`, `SendNoticeAsync(NoticeDraft d) -> Task<Notice>`, `RevokeNoticeAsync(string id)`.
- Produces: `BackgroundPc` gains `Func<PackageEntry, IReadOnlyList<InstalledApp>> FindInstalled` and `string NoticeDir` (default `%ProgramData%\SecureInstaller`).
- Job order in `RunAsync`: after attendance, before the rescan: send read marks (`NoticeFile.ReadMarks`) → fetch notices (cached unit, `PositionalIds`) → `Outdated.List(pc.Settings.Packages(), pc.FindInstalled)` → `NoticeFile.EnsureMarksDir` + `NoticeFile.Write`. A failed fetch keeps the notices of the previous file; a 404 server writes an empty notice list.

- [ ] **Step 1: Failing tests:** `Writes_updates_and_notices_after_attendance`; `Old_server_404_writes_no_notices_and_run_goes_on`; `Read_marks_are_sent`; `Unreachable_server_keeps_previous_notices`.
- [ ] **Step 2–4:** red → implement → green.
- [ ] **Step 5:** Commit `feat: the background run writes thong-bao.json`.

### Task 4: Notifier exe (.NET Framework 4.6.2)

**Files:**
- Create: `src/Installer.Notifier/Installer.Notifier.csproj` (WinExe, `net462`, `UseWPF`, AssemblyName `SecureInstaller.ThongBao`, `app.manifest` asInvoker, icon from App, Be Vietnam Pro fonts embedded from `src/Installer.App/Fonts`), `src/Installer.Notifier/NoticePick.cs` (pure logic, no WPF), `src/Installer.Notifier/CornerWindow.xaml(.cs)`, `src/Installer.Notifier/Program.cs`
- Modify: `SecureInstaller.sln`
- Test: `tests/Installer.App.Tests/NoticePickTests.cs` (links `..\..\src\Installer.Notifier\NoticePick.cs` with `<Compile Include … Link>`)

**Interfaces:**
- Consumes: the JSON shape of Task 1 (read with `DataContractJsonSerializer`, contracts inside `NoticePick.cs`).
- Produces: `NoticePick.Choose(string json, Func<string, bool> isRead, Func<string, bool> wasShown, DateTime today, DateTime? lastUpdateBoxDay) -> Pick?` with `Pick(Kind Kind, string Label, string Title, string Body, string? NoticeId)`, `enum Kind { Important, Normal, Updates }`; order: newest unread Important → newest not-shown Normal → Updates when count > 0 and `lastUpdateBoxDay != today`; notices with `to < today` dropped; bad JSON → null.
- Marks: `<ProgramData>\SecureInstaller\thong-bao-da-doc\<id>.doc` (read; written on `Xem chi tiết` or a click on the box), `<id>.hien` (Normal shown); per-user `%LOCALAPPDATA%\SecureInstaller\thong-bao-ngay.txt` (last Updates box day).
- Buttons: main → write mark, start `Path.Combine(<own folder>, "SecureInstaller.exe")` (UseShellExecute, so UAC asks), exit; `Để sau`/✕ → exit (Important shows again next run).

- [ ] **Step 1: Failing tests:** `Important_before_normal_before_updates`; `Read_important_and_shown_normal_are_skipped`; `Updates_once_a_day`; `Expired_notice_is_dropped`; `Garbage_or_empty_json_gives_null`; `Names_text_lists_three_then_rest` (`"A, B, C và 2 phần mềm khác"`).
- [ ] **Step 2–4:** red → implement `NoticePick` → green. Then the window per mockups 25a/25b (render to PNG for approval, Task 8).
- [ ] **Step 5:** Commit `feat: SecureInstaller.ThongBao.exe corner box`.

### Task 5: Task registration, build, MSI

**Files:**
- Create: `src/Installer.Core/Platform/NoticeTask.cs`
- Modify: `src/Installer.App/Background.cs` (`Register` also ensures `NoticeTask`), `build/build-portable.ps1` (publish the notifier into `$appDir`: `dotnet build -c Release` of the net462 project, copy `SecureInstaller.ThongBao.exe` + `.exe.config` only), `build/may-tram.wxs` (custom action deleting task `SecureInstaller - Thong bao`; delete `[CommonAppDataFolder]SecureInstaller\thong-bao.json` and `thong-bao-da-doc` on uninstall)
- Test: `tests/Installer.Core.Tests/NoticeTaskTests.cs`

**Interfaces:**
- Produces: `NoticeTask.Name = "SecureInstaller - Thong bao"`, `NoticeTask.Ensure(string exe, Func<string[], (int, string)>? run = null, string? workDir = null)` like `BackgroundTask.Ensure` (version mark, re-register when the exe path changes). XML: `LogonTrigger` (any user, delay PT1M) + `TimeTrigger` repeating PT4H; principal `<GroupId>S-1-5-32-545</GroupId>` with `<RunLevel>LeastPrivilege</RunLevel>`; `MultipleInstancesPolicy IgnoreNew`; `ExecutionTimeLimit PT4H (a Quan trọng box stays until pressed)`; no arguments.

- [ ] **Step 1: Failing tests:** `Xml_runs_for_users_without_elevation` (GroupId S-1-5-32-545, LeastPrivilege, LogonTrigger, PT4H); `Ensure_skips_when_same_exe`; `Ensure_recreates_when_exe_moved`.
- [ ] **Step 2–4:** red → implement → green; `build-portable.ps1 -Out <tmp>` succeeds and prints a size ≤ 120 MB with the notifier beside the exe.
- [ ] **Step 5:** Commit `feat: register the notice task; ship the notifier in builds and the MSI`.

### Task 6: App — banner (25c) and the Thông báo page for every account (29b)

**Files:**
- Create: `src/Installer.App/ViewModels/NoticeBannerViewModel.cs`, `src/Installer.App/ViewModels/NoticesViewModel.cs`, `src/Installer.App/Views/NoticesView.xaml(.cs)`
- Modify: `src/Installer.App/Views/SidePanel.xaml` + `MainViewModel` (item `Thông báo` with unread badge, server mode only, after the last item / after Quản trị), corner box `Xem chi tiết` → the program opens on this page (`SecureInstaller.exe --thong-bao`, handled after login)
- Modify: `src/Installer.App/ViewModels/PackageListViewModel.cs` (`ObservableCollection<NoticeBannerViewModel> Notices`), `src/Installer.App/Views/PackageListView.xaml` (banners under the heading, above the stat cards), `src/Installer.App/AppServices.cs` (server mode, after the list is built: `GetNoticesAsync(unit, ids)` off the UI thread, drop ids that have a `.doc` mark; "Đã đọc" → `SendNoticeReadAsync` + write the `.doc` mark, remove the banner)
- Test: `tests/Installer.App.Tests/NoticeBannerTests.cs`

**Interfaces:**
- Consumes: Task 3 client calls, Task 1 `NoticeFile.MarksDir`.
- Produces: `NoticeBannerViewModel(Notice n, bool read, Func<Notice, Task> markRead)` with `Header` (banner text, or the page card header incl. `QUAN TRỌNG`/`ĐÃ ĐỌC`), `Title`, `Body`, `IsImportant`, `IsRead`, `MarkReadCommand`; `NoticesViewModel` (one per session; `days=30` list, unread first then newest; `UnreadCount` feeds the side badge and the banner list of `PackageListViewModel`; marking read in one place updates both).

- [ ] **Step 1: Failing tests:** `Header_has_sent_date`; `Page_lists_unread_first_and_counts_badge`; `Empty_text_when_none`; `Read_on_page_removes_banner`; `Mark_read_removes_banner_and_sends_once`; `Already_marked_notice_has_no_banner`; `Old_server_404_shows_no_banner_and_no_error`; `Folder_mode_has_no_banner`.
- [ ] **Step 2–4:** red → implement → green.
- [ ] **Step 5:** Commit `feat: Thông báo page and unread banner`.

### Task 7: App — Thông báo page of the server Admin (mockup 29a)

**Files:**
- Create: `src/Installer.App/ViewModels/AdminViewModel.Notices.cs`
- Modify: `src/Installer.Core/Vault/IAdminBackend.cs` (`IReadOnlyList<NoticeAdminRow> ListNotices()`, `Notice SendNotice(NoticeDraft d)`, `void RevokeNotice(string id)`; folder mode throws `NotSupportedException` like the Máy chủ tab), `src/Installer.Core/Server/ServerAdminBackend.cs`, `src/Installer.Core/Vault/FolderAdminBackend.cs`, `src/Installer.App/Views/NoticesView.xaml` (Admin variant: form + sent list, shown when the session is the server Admin), `src/Installer.App/ViewModels/AdminViewModel.cs` (log labels `notice-send`, `notice-revoke`), `tests/Installer.App.Tests/FakeServerAdmin.cs`
- Test: `tests/Installer.App.Tests/AdminNoticesTests.cs`

**Interfaces:**
- Produces: `NoticeTitle`, `NoticeBody`, `NoticeAllUnits` (bool), `NoticeUnits` (ticked from `Catalog.Units`), `NoticeFrom`, `NoticeTo` (defaults today / today + 7), `NoticeImportant`, `SendNoticeCommand` (disabled while `NoticeDraft.Check` fails; logs `notice-send` with the title as Detail), `NoticeTicks` (`TickSet<NoticeRow>`, STT + select-all), `RevokeNoticesCommand` (asks the confirm string, logs `notice-revoke` per notice), `CancelNoticeCommand` (clears the form).

- [ ] **Step 1: Failing tests:** `Send_builds_draft_and_logs`; `Send_disabled_for_empty_title_or_reversed_dates`; `Rows_show_units_and_read_counts` (`"LamThao, HoaBinh"`, `"412 / 500"`); `Revoke_asks_and_logs`; `Folder_mode_has_no_notices_item`.
- [ ] **Step 2–4:** red → implement → green.
- [ ] **Step 5:** Commit `feat: send, list and revoke notices`.

### Task 7b: App — Quản trị tabs in four groups (mockups 29c, 29d)

**Files:**
- Modify: `src/Installer.App/Views/AdminView.xaml` (group bar with `SegTab` + the existing `AdminTab` row showing only the group's tabs), `src/Installer.App/ViewModels/AdminViewModel.cs` (`SelectedGroup`, mapping tab index ↔ group; every existing jump such as `SelectedTabIndex = HistoryTabIndex` or `DriverTabIndex` also selects its group; group labels with summed counts)
- Test: `tests/Installer.App.Tests/AdminGroupsTests.cs`

**Interfaces:**
- Produces: `AdminViewModel.Groups` (4 items: `Label` like `Theo dõi 3` or `Kho phần mềm`, `Tabs` indexes), `SelectedGroup`, `SelectGroupCommand(int)` (opens the group's first visible tab); `SelectedTabIndex` stays the single source of the open tab.

- [ ] **Step 1: Failing tests:** `Each_tab_belongs_to_one_group`; `Jump_to_history_selects_theo_doi`; `Group_label_sums_red_counts` (`Lỗi (2)` + `Thiết bị cần xử lý (1)` → `Theo dõi 3`); `Folder_mode_cai_dat_has_only_cau_hinh_quet`.
- [ ] **Step 2–4:** red → implement → green; render 29c/29d-like PNGs for the user.
- [ ] **Step 5:** Commit `feat: Quản trị tabs in four groups`.

### Task 8: Screens, docs, VM check

- [ ] Render the corner box (both kinds), the banner, the Thông báo page (both variants) and the grouped Quản trị to `D:\SecureInstaller-3.1-anh-duyet\<dd-MM>\that-29*.png` with made-up data; get the user's approval before any test build.
- [ ] `CLAUDE.md` (status line, one architecture paragraph), `docs/HUONG-DAN-MAY-CHU.md` (Thông báo: who sees what, 4 h delay, no secrets), `docs/e2e-server-checklist.md` item 22 (send to one unit on SI-SRV → SI-CL1 shows the box after logon; Quan trọng stays, Thường hides; "Xem chi tiết" opens with UAC; read count rises after the next background run; revoke), decision log `docs/superpowers/backlog-3h.md`.
- [ ] Run checklist item 22 on SI-SRV + SI-CL1 (throw-away VMs, test password only).
- [ ] Commit `docs: plan 3h notes, guide and checklist item 22`.
