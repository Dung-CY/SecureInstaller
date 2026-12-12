# SecureInstaller 3c — trang Máy in, máy scan; tự sửa lỗi; thanh bên; đăng xuất; tiến trình sau đăng nhập

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:subagent-driven-development. Execute task by task, TDD.

**Goal:** A printer/scanner page that finds and repairs common USB printer/scanner errors without any typing by the user, reports what it cannot fix to the admin, lets a user take vault drivers to another PC; plus a side panel that stays open, a logout button, and a login screen that opens at once.

**Approved by the user 2026-12-12:** mockups `D:\SecureInstaller-3.1-anh-duyet\12-12\mau-1…mau-6*.png` (the visual source of truth). Extra decisions: errors are **detected by the program, the user never types a code**; USB devices only (no shared/LAN printers, no change to RPC or PrintNightmare settings, ever).

**Spec basis:** `docs/superpowers/specs/2026-12-09-secureinstaller-driver-design.md` + this file. Base: plan 3b on `feat/server-2a`.

## Global Constraints
- Everything in CLAUDE.md binds: Windows 10 1607+ and 11 x64 every edition; every Windows read behind an interface with a fake; a failed read never crashes and never becomes a false error; Vietnamese UI; every dialog through `Views.Dim.While`; every list STT + select-all, headers exactly over values, equal-width buttons, secondary buttons not blue-filled; never run a vendor .exe; never `pnputil /export-driver`; nothing uploads driver files.
- Work that touches WMI, registry, services, network or files runs off the UI thread.
- A device that works is never changed unless the user presses a button for it.
- Deleting waiting print jobs always asks first and says the jobs are lost.
- Repairs act only on USB printers/scanners and on the services `Spooler` and `stisvc`.
- Verbatim labels: side item and page title "Máy in, máy scan"; subtitle "Cài driver, sửa lỗi thường gặp và tải driver cho máy khác."; cards "Thiết bị đang kết nối", "Driver máy in, máy scan", "Hướng dẫn cài chung"; driver filter "Tất cả (n)", "Máy in (n)", "Máy scan (n)"; buttons "Quét lại thiết bị", "Cài ngay", "Sửa lỗi", "Kiểm tra", "Tải về…", "Lưu hướng dẫn ra tệp…", "In thử", "Thử lại", "Đóng"; states "Chưa có driver", "Đang dùng tốt", "Kho chưa có driver, đã báo quản trị", "Có lỗi: {0}"; admin tab "Thiết bị cần xử lý" (was "Thiết bị chưa có driver"); button "Đánh dấu đã xử lý"; side panel "Đăng xuất"; login card "Đang vào hệ thống…" with steps "Kết nối máy chủ", "Kiểm tra tài khoản", "Tải danh mục phần mềm", "Chuẩn bị thông tin máy".
- Log action for an unfixed problem: `driver-problem` (label "Thiết bị có lỗi"), at most once per device + problem per machine per local day, Detail = `DriverReport` JSON, its `Note` = the problem and what was tried. Admin mark: `driver-problem-done` (label "Đã xử lý thiết bị").
- Commits end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. No network in tests; no test changes a real service, device or printer.

## Review Focus
1. One physical USB printer appears to WMI twice (the `USB\VID…` parent and the `USBPRINT\…` child): the page shows one row. Multifunction: one printer row and one scanner row. (Task 3)
2. An old error in the Windows log from before a successful repair, or older than 24 hours, is not shown as a current error. (Task 3)
3. A repair step fails or is refused: the dialog says so, the problem is reported once, and nothing claims "Đã sửa xong". (Tasks 3, 4)
4. Logging out or losing the server session while an install queue runs; pressing Đăng nhập twice; the server down; a newer release found while typing. (Tasks 1, 2)
5. Download to a USB stick that is full, read-only or pulled out: a clear message, no half folder left that looks complete. (Task 5)

---

### Task 1: Side panel stays open, collapse button, "Đăng xuất"
**Files:** `Views/SidePanel.xaml(.cs)`, `Views/MainWindow.xaml`, `ViewModels/MainViewModel.cs`, `ViewModels/PackageListViewModel.cs`, `AppServices.cs`, new `src/Installer.App/UiState.cs`; tests in `tests/Installer.App.Tests`.
- Mockups 1 and 2. The panel starts open (252 px) and **pushes** the page (the slot column follows the panel's width); the button "‹" beside the brand collapses it to the 76 px rail; "›" under the logo opens it. No opening on hover or Tab focus. On the rail every item has its label as tooltip and automation name, keyboard focus works, badge dots stay. "Đổi mật khẩu" shows on the rail as an icon too.
- `UiState`: `%LOCALAPPDATA%\SecureInstaller\ui.json` `{ "sidePanelOpen": true }`; missing/broken/unwritable = open, never throws.
- "Đăng xuất" under "Đổi mật khẩu" for every account, guests included. Disabled with a tooltip while `MainViewModel.CloseBlockedMessage` is not null (queue running, admin busy). It ends the session in both modes: folder mode releases the session lock and stops the heartbeat; server mode uses the existing `EndServerSession` (off the UI thread); then the login screen with empty fields and `Home`, badges, background queue cleared.
- Tests: state file round trip and broken file; logout in folder mode releases the lock so another machine id can log in; logout blocked while a queue runs; after logout `ShowShell` is false and stale background callbacks (`_gen`) do nothing.
- [ ] Failing tests → implement → suites pass → commit.

### Task 2: Login at once, progress card after "Đăng nhập"
**Files:** `App.xaml.cs`, `ViewModels/StartupViewModel.cs`, `ViewModels/LoginViewModel.cs`, `Views/StartupView.xaml`, `Views/LoginView.xaml`, `AppServices.cs`; tests beside the existing Startup/Login tests.
- Mockup 6. Installed program, nothing staged: the login screen opens immediately; the connection and update check run in the background and never block typing. The first-run install and an already staged update keep their card **before** the login, as today.
- On "Đăng nhập" (and "Vào chế độ khách") the card replaces the login screen and shows the four steps as they really happen; folder mode shows "Kiểm tra tài khoản" and "Chuẩn bị thông tin máy" only. A step is ticked only when it is done.
- **The update check finishes (existing 12 s limit) before the password is sent.** A newer signed release → the existing "Đang cập nhật…" card and restart; the user logs in again after it. All existing refusal, retry and anti-rollback rules stay.
- Failure → back to the login screen with the message, user name kept, password cleared. A second press while running does nothing.
- The slow parts of `AppServices.OnLoggedIn` (BIOS serial, BitLocker, IPv6, Secure Boot, cache) move off the UI thread under the last step.
- Tests: login visible before the check ends; password not sent until the check ends; newer release → no login call, staging starts; wrong password → login screen with the name kept; server down; double press; folder mode steps.
- [ ] Failing tests → implement → suites pass → commit.

### Task 3: Core — device state, problem detection, repair
**Files:** new `src/Installer.Core/Drivers/DeviceHealth.cs`, `DeviceRepair.cs`, `WindowsDeviceRepairPlatform.cs`; modify `UsbDevices.cs`, `DriverInstaller.cs`, `DriverReports.cs`; tests `tests/Installer.Core.Tests/Drivers/`.
- `DeviceHealth.Read(...)` → `List<DeviceState>` (one per physical device and kind: grouped by `ContainerID` from `HKLM\SYSTEM\CurrentControlSet\Enum\<DeviceID>`, the `USBPRINT` child preferred), each with the print queue (matched by the `USB00x` suffix of the USBPRINT instance id = `Win32_Printer.PortName`), and an ordered list of `DeviceProblem`:
  - `NoDriver` (code 28), `Disabled` (22), `DeviceError(code)` (any other non-zero), `ServiceStopped` (Spooler for printers, stisvc for scanners only when its start type is disabled or a scan device fails), `Offline` (WorkOffline), `Paused`, `StuckJobs(count)` (jobs in error, or the oldest waiting over 10 minutes while nothing prints), `PrintError(0x…)` from `Microsoft-Windows-PrintService/Admin`.
  - Print errors: read through `IEventLogReader`, ids 215, 319, 320, 361, 365, 367, 372, 866 (808 dropped in review: spooler wide, cannot be tied to a printer); the Win32 code from the event's properties (index per id, checked against the provider's templates), only for this queue/driver, only the last 24 h and after the last successful repair (`%ProgramData%\SecureInstaller\device-repair.json`). Code 0 is no error.
  - Vietnamese text per problem; known codes (0x2, 0x5, 0x57, 0x7E, 0x3E3, 0x6BA, 0x709) get a plain explanation, others "mã 0x…".
- `DeviceRepair(IDeviceRepairPlatform)`: `RepairAsync(state, driver?, confirmDeleteJobs, progress, ct)` → `RepairResult(List<RepairStep(Text, Outcome, Ok)>, Fixed)`. Steps only for problems found: set start type/start the service; enable the device; restart the device (cfgmgr32 disable/enable, re-enumerate; no `pnputil` verbs newer than 1607); clear offline; resume; delete stuck jobs after `confirmDeleteJobs`; for driver codes restart the spooler and reinstall the vault driver when there is one. Then read the state again: `Fixed` only when no problem is left. Every step failure is caught and shown.
- `DriverInstaller`: after `DriverNotTaken`/`DriverInstallFailed`, one repair (never deleting jobs) and one retry; the outcome note says so. Reinstalling over a working device is allowed only through `DeviceRepair`.
- `DriverReports`: `ProblemAction`, `ToProblemLog(...)` with the daily dedupe, `ProblemDoneAction`.
- Tests with fakes for every problem, every step, Review Focus 1–3, unreadable WMI/registry/event log → no problem invented.
- [ ] Failing tests → implement → suites pass → commit.

### Task 4: Page "Máy in, máy scan" and repair dialog
**Files:** new `ViewModels/DevicesViewModel.cs`, `Views/DevicesView.xaml(.cs)`, `ViewModels/RepairResultViewModel.cs`, `Views/RepairResultView.xaml(.cs)`; modify `MainViewModel.cs`, `SidePanel.xaml`, `MainWindow.xaml`, `AppServices.cs`, `PackageListViewModel.cs`.
- Mockups `mau-3-…-v3` (guide folded), `mau-3b-…-v3` (guide open) and `mau-4-…-v2` for its dialogs only (approved by the user 2026-12-12 with the guide moved to the top) (they replace the first mau-3 and mau-4; user request 2026-12-12). Side item under "Cài phần mềm" for **every account, guests and unit accounts included**. An account that never installs (server admin, `CanInstall` false) sees the page too, with the guide and downloads, but without "Cài ngay"/"Sửa lỗi"/"Kiểm tra"; badge = devices that need action (no driver with a vault match, or a problem). The group on the main screen stays, and its rows follow the same states.
- "Cài ngay" goes through the existing queue; "Sửa lỗi"/"Kiểm tra" run `DeviceRepair` and open the result dialog (case A / case B of mockup 4); case B writes `driver-problem` and says "Chưa tự sửa được. Đã gửi lỗi cho quản trị." only when the log entry was accepted, else that the report will be sent when the connection is back. "In thử" prints Windows' test page, printers only. One repair at a time; locked while a queue runs.
- "Hướng dẫn cài chung" is **folded by default**: one row at the **top** of the page, under the title and above the two lists (title, "Dùng cho mọi máy in, máy scan cắm USB.", chevron). A click, Enter or Space anywhere on the row unfolds it downwards (`Controls/Reveal`), again folds it; the two lists below move down, scroll and are never covered; `DriverGuide.Fallback` is a note after the steps; "Lưu hướng dẫn ra tệp…" shows only when unfolded. Text: the six steps of mockup 3 from one Core text (`DriverGuide`), also used by Task 5.
- Tests: rows, badge, states, commands, dialog texts for both cases, offline report text.
- [ ] Failing tests → implement → suites pass → commit.

### Task 5: "Tải về…" drivers for another PC
**Files:** new `src/Installer.Core/Drivers/DriverExport.cs`; modify `DevicesViewModel.cs`, `DevicesView.xaml`, `AppServices.cs`.
- "Driver máy in, máy scan": the type filter with counts (a multifunction driver counts under both; the filter works together with the search, select-all ticks only the rows shown, "Tải về… (n)" counts and downloads every ticked row, also ones the filter hides), search, STT, select-all, columns of mockup 3 v3. "Tải về… (n)" → folder picker → for each driver: SHA-256 check, decrypt through `IRepositorySource` into a `.part` folder, then rename to `Driver may in\<đời máy>` (safe file name, unique), plus `CAI-DRIVER.cmd` in each driver folder (way 1, chosen by the user 2026-12-12 knowing that a file on the stick can be altered) and `HUONG-DAN-CAI-DRIVER.txt` (UTF-8 BOM, `DriverGuide`). Overwrites an earlier download of the same driver. Progress + Hủy; free space checked first. Only public Microsoft-signed driver files leave the vault; logged as `driver-export` ("Tải driver ra ngoài").
- "Lưu hướng dẫn ra tệp…" saves the same text.
- Tests: content equals the packed folder, guide present, full disk/read-only/cancel leave no finished-looking folder, name collisions and illegal characters.
- [ ] Failing tests → implement → suites pass → commit.

### Task 6: Admin "Thiết bị cần xử lý"
**Files:** `AdminViewModel.MissingDrivers.cs`, `AdminView.xaml`, `AdminViewModel.cs` (labels), `DriverReports.cs`, dashboard text if it names the tab.
- Mockup 5. Rows: problems first ("Cài lỗi (mã …)" / "Có lỗi: …"), then "Chưa có driver", then "Kho chưa có driver"; state filter; column "Đã thử tự sửa". "Đánh dấu đã xử lý" hides problem rows until a newer report arrives (log entry `driver-problem-done` with the device keys, so every admin PC agrees). Export to the Updater takes only rows without a vault driver. Tab title shows the count once loaded.
- Server mode: the new actions are read like the other driver actions (pages, index).
- Tests: order, filter, mark done and reappear, export filter, both backends.
- [ ] Failing tests → implement → suites pass → commit.

### Task 7: Pictures, docs, final review
- Render every changed screen to `D:\SecureInstaller-3.1-anh-duyet\<dd-MM>\real-…png` (panel open and rail, devices page, both dialogs, admin tab, login + card) for the user's approval. No build before it.
- Guide section 10, user guide `docs/HUONG-DAN-SU-DUNG.txt`, checklist items, CLAUDE.md, `docs/superpowers/backlog-3c.md`.
- Whole-range review, one fix wave.
