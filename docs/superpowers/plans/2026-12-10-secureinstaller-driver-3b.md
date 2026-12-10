# SecureInstaller 3b — driver máy in, máy scan (USB) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** SecureInstaller finds USB printers/scanners without a driver, installs a WHQL driver from the vault on one click, reports devices the vault lacks, and the Cập nhật app fetches those drivers from the Microsoft Update Catalog into the same update zip.

**Architecture:** A driver is stored as an ordinary **hidden Zip `PackageEntry`** (id `drv-<first 12 hex of the .cat SHA-256>`) so blob encryption, per-package keys, server key/blob endpoints, push-server, entry hashes and blob reference checks all work unchanged; its metadata (hardware IDs, class, DriverVer, signer…) lives in a new list `Catalog.Drivers` (`DriverInfo`, keyed by `PackageId`) and in a new `CatalogHeader.Drivers` field. Old clients see only a hidden package and ignore the unknown field; no new `InstallerType` value. Devices are read with WMI (`Win32_PnPEntity`, `Win32_PnPSignedDriver`), reports travel as normal log entries (`driver-missing` / `driver-seen`) and the admin list aggregates them from `ReadLogs`.

**Tech Stack:** .NET 8 `net8.0-windows`, WPF + CommunityToolkit.Mvvm, xUnit, `pnputil.exe`, `expand.exe`, winspool `SetDefaultPrinter`, `System.Security.Cryptography.Pkcs.SignedCms`.

**Spec:** `docs/superpowers/specs/2026-12-09-secureinstaller-driver-design.md` (approved 2026-12-10). Planner calls for the spec's §6 are recorded in "Planner decisions" below.

## Global Constraints

- Branch `feat/server-2a`; Windows 10 1607+ and 11, x64 only; every Windows edition (`docs/compatibility.md`); a WMI/registry read failure never crashes, it yields "no devices" / "unknown".
- USB devices only. A device with `ConfigManagerErrorCode = 0` is never touched and never reported as `driver-missing`.
- **Never** run a vendor `.exe`, never `pnputil /export-driver`, never upload driver files from a client. "Thêm driver…" refuses `.exe` (`Strings.DriverExeRefused`).
- Accept a driver package only when: an INF of `Class=Printer` or `Class=Image` exists; every INF has an `NTamd64…` models section; every file the INF lists in `SourceDisksFiles` / `SourceDisksFiles.amd64` exists; each INF's `.cat` is validly signed with leaf CN `Microsoft Windows Hardware Compatibility Publisher` and EKU `1.3.6.1.4.1.311.10.3.5`. Companion INFs (`Dot4`, `Dot4Print`, `USB`, `Ports`, any other class) may ride along in the same package.
- Dedupe by SHA-256 of the main (Printer/Image) INF's `.cat`: an existing one → `Strings.DriverExists`, nothing added.
- Ranking when several drivers match one device: exact hardware ID (earlier = more specific in the device's list wins) > compatible ID > newer `DriverVer`.
- No "Hiện" toggle: a driver in the vault is offered at once; "Xóa" removes it. The user must click "Cài ngay": nothing installs without a click.
- Default printer is set only after a successful install, only on the print queue that appeared during this install on a `USB…` port, for the interactive Windows user, with "Để Windows quản lý máy in mặc định" turned off.
- Log actions (verbatim): `driver-missing`, `driver-seen`, `driver-install`, `driver-add`, `driver-remove`. `driver-missing`/`driver-seen`: at most once per device key per machine per local day.
- Admin list hides a row once the vault has a matching driver, or when its last report is older than 90 days.
- Export file name `thieu-driver-yyyyMMdd-HHmm.json`; update-zip items for drivers have `Kind = "Driver"`.
- UI strings (verbatim): group "Máy in, máy scan"; row "{0} chưa có driver"; button "Cài ngay"; no-match note "đã báo quản trị"; unnamed "Máy in (chưa rõ tên)" / "Máy scan (chưa rõ tên)"; admin tabs "Driver" and "Thiết bị chưa có driver"; buttons "Thêm driver…", "Xóa", "Xuất danh sách cho máy Cập nhật…"; labels "Chưa có driver", "Kho chưa có driver"; Updater button "Mở danh sách thiếu driver…"; Updater row results "Đã tải", "Không tìm thấy", "Lỗi: {0}". Strings marked *(draft)* below may be reworded at the mockup gate; the gate's approved text then wins.
- UI: mockup approved before any XAML (gate before Task 6); rendered PNGs (to `D:\SecureInstaller-3.1-anh-duyet\<dd-MM>\`) approved before any build. Every list: STT + select-all, headers over values, equal-width buttons, secondary buttons not blue; every dialog/picker goes through `Views.Dim.While`.
- Every commit ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Tests never run a downloaded file and never hit the network.

## Planner decisions (spec §6)

- **Storage:** hidden Zip `PackageEntry` + `Catalog.Drivers` metadata (above). `PackageVisibility` gains a driver rule so non-admin server roles may fetch driver keys/blobs. Known limit: a pre-3b admin app saving the folder vault drops `Catalog.Drivers` (same as every new field); the orphan hidden packages stay harmless.
- **Device reading:** WMI through the existing `IWmi` (fakeable), not SetupAPI.
- **Default printer:** new print queue = `Win32_Printer` names after install minus before, port starting `USB`. Interactive user = owner SID of `explorer.exe` in the app's session. Write `HKU\<sid>\Software\Microsoft\Windows NT\CurrentVersion\Windows`: `LegacyDefaultPrinterMode` = 1 (DWORD) and `Device` = `"<printer>,winspool,<port>"`; when that SID is the process user also call `SetDefaultPrinter(<printer>)`. No SID found → no default, log note.
- **INF parsing:** own small parser: sections, `;` comments, quoted values, `%key%` from `[Strings]` (first language section only), line continuations `\`. `[Manufacturer]` entries `name = section, NTamd64[.x…]…`: take only decorations starting `NTamd64` (case-insensitive). Models line `desc = install, hwid[, compat…]`. `Include`/`Needs` ignored (inbox INFs). `CatalogFile.NTamd64` wins over `CatalogFile`.
- **Server reports:** no new table: the admin reads `ReadLogs(new LogQuery(From: now-90d, Action: …, Take: 200))` page by page (Skip) and aggregates in Core.
- **Header:** `CatalogHeader` gets `List<DriverInfo>? Drivers` (appended last, `JsonIgnore(WhenWritingNull)`); the header is signed over its raw JSON so old clients still verify it.
- **Microsoft Update Catalog:** `GET https://www.catalog.update.microsoft.com/Search.aspx?q=<id>` → rows; `POST …/DownloadDialog.aspx` with `updateIDs=[{"size":0,"languages":"","uidInfo":"<guid>","updateID":"<guid>"}]` → `downloadInformation[0].files[0].url = '…'`. Download hosts allowed: `*.windowsupdate.com`, `*.download.microsoft.com`; `http://` is rewritten to `https://`.
- **.cab extraction:** `%SystemRoot%\System32\expand.exe -F:* <cab> <dir>` (a Windows tool, the cab is never executed); output is then checked like any folder.

## Review Focus

1. **A multifunction printer whose scan half reports `USB\Class_FF` and whose print half is already working** — the scan half alone is listed (as the printer's scan part, name from the sibling), and the working half is not reported as missing. Test in Task 3.
2. **INF with `%strings%` in the models section names, decorated `NTamd64.10.0...16299`, and a `NTx86` section** — only the amd64 IDs are stored, names resolved. Test in Task 1.
3. **Two drivers match: one by compatible ID with a newer DriverVer, one by exact hardware ID older** — the exact one is chosen. Test in Task 3.
4. **pnputil returns 0 but the device still shows code 28 after the wait** — the queue row fails with `Strings.DriverNotTaken`, no default printer set, `driver-install` logged as failed. Test in Task 4.
5. **A downloaded .cab whose .cat is signed by the vendor (not Microsoft), or whose `[Models]` lacks the wanted ID** — Updater row "Lỗi: …", nothing exported; the admin import refuses the same file. Tests in Tasks 2 and 9.

---

### Task 1: INF parser, driver model, catalog + header fields

**Files:**
- Create: `src/Installer.Core/Drivers/InfFile.cs`, `src/Installer.Core/Drivers/DriverModel.cs`
- Modify: `src/Installer.Core/Model/Catalog.cs`, `src/Installer.Core/Server/CatalogHeader.cs`, `src/Installer.Core/Server/AccountRole.cs`
- Test: `tests/Installer.Core.Tests/Drivers/InfFileTests.cs`, `tests/Installer.Core.Tests/Server/CatalogHeaderTests.cs` (add)

**Interfaces:**
- Produces:
  - `record InfModel(string Name, string HardwareId, List<string> CompatibleIds)`
  - `sealed class InfFile { static InfFile Parse(string text); string? Class; string? Provider; string? DriverVer /* "mm/dd/yyyy,version" raw */; string? CatalogFileAmd64; bool HasAmd64; List<InfModel> Amd64Models; List<string> SourceFiles /* SourceDisksFiles + .amd64 keys */ }` — `Parse` never throws on odd text (unknown lines skipped).
  - `static (DateTime? Date, Version? Version) InfFile.SplitDriverVer(string? raw)`
  - `record DriverInfo(string PackageId, string Name, string Class /* "Printer"|"Image" */, string? Provider, string? DriverVer, List<string> HardwareIds, List<string> Models, string CatSha256, string Signer, string? ScanAppId = null)`
  - `Catalog` gains last parameter `List<DriverInfo>? Drivers = null` (`JsonIgnore(WhenWritingNull)`); `CatalogHeader` gains last `List<DriverInfo>? Drivers = null`, filled by `Build`, restored by `Open`.
  - `static class DriverIds { const string Prefix = "drv-"; static string For(string catSha256) => Prefix + catSha256[..12].ToLowerInvariant(); static bool IsDriver(Catalog c, string packageId); }`
  - `PackageVisibility.Visible(PackageEntry p, AccountRole r, Catalog? c)` — true for any role when `DriverIds.IsDriver(c, p.Id)`; otherwise the old rule. `CatalogHeader.View` and the server's `ClientEndpoints.Visible` use it.

- [ ] **Step 1: Write failing tests** `InfFileTests`:
  - `Parses_amd64_models_with_strings_and_decorations`: INF text with `[Manufacturer] %Mfg% = Canon, NTamd64.10.0...16299, NTx86`, `[Canon.NTamd64.10.0...16299] %LBP% = Inst, USBPRINT\CanonLBP2900287A, LBP2900`, `[Canon.NTx86] "X86only" = I, USB\VID_04A9&PID_FFFF`, `[Strings] Mfg="Canon" LBP="Canon LBP2900"`, `Class=Printer`, `DriverVer=07/12/2013,3.30.0.0`, `CatalogFile.NTamd64=cnab4std.cat` → `Class=="Printer"`, `HasAmd64`, one model `("Canon LBP2900","USBPRINT\CanonLBP2900287A",["LBP2900"])`, `CatalogFileAmd64=="cnab4std.cat"`, no `VID_04A9&PID_FFFF` anywhere.
  - `No_amd64_section_means_HasAmd64_false`; `Comments_quotes_and_continuations`; `SplitDriverVer("07/12/2013,3.30.0.0")` → `(2013-07-12, 3.30.0.0)`; `Garbage_text_does_not_throw`.
  - `CatalogHeaderTests.Drivers_round_trip_through_header` (Build→Sign→Open keeps `Drivers`); `Header_without_drivers_has_no_drivers_key` (JSON lacks `"drivers"`); `Driver_package_visible_to_guest_role`.
- [ ] **Step 2: Run** `dotnet test tests/Installer.Core.Tests --filter "InfFileTests|CatalogHeaderTests"` → FAIL (types missing).
- [ ] **Step 3: Implement** the records, parser and field additions per Interfaces and "Planner decisions › INF parsing".
- [ ] **Step 4: Run** the same filter, then the whole `tests/Installer.Core.Tests` and `tests/Installer.Server.Tests` → PASS.
- [ ] **Step 5: Commit** `feat(drivers): INF parser, DriverInfo, Catalog.Drivers in catalog and signed header`.

### Task 2: Driver checks and vault add/remove

**Files:**
- Create: `src/Installer.Core/Drivers/DriverCheck.cs`, `src/Installer.Core/Drivers/DriverSource.cs`
- Modify: `src/Installer.Core/Vault/VaultAdmin.cs`, `IAdminBackend.cs`, `FolderAdminBackend.cs`, `src/Installer.Core/Server/ServerAdminBackend.cs`, `src/Installer.Core/Strings.cs`
- Test: `tests/Installer.Core.Tests/Drivers/DriverCheckTests.cs`, `tests/Installer.Core.Tests/Vault/VaultAdminDriverTests.cs`

**Interfaces:**
- Consumes: Task 1 types.
- Produces:
  - `record CatSignature(bool Valid, string? Signer, bool Microsoft)`; `static class DriverCheck { static CatSignature ReadCat(string catPath); static DriverInfo Check(string folder, Func<string, CatSignature>? cat = null) }` — `Check` throws `UserMessageException` with the strings below; returns `DriverInfo` with `PackageId = DriverIds.For(catSha)`, `Name` = first model name of the main INF, `Models` = distinct model names, `HardwareIds` = all amd64 hw + compatible IDs of every INF (distinct, upper-case), `Signer` = main cat signer. `ReadCat` uses `Authenticode.Read` for validity and `SignedCms` on the file bytes for the leaf EKU; `Microsoft` = valid && CN matches && EKU present.
  - `static class DriverSource { static string Prepare(string picked, string workDir) }` — folder → itself; `.inf` → its folder; `.zip` → extracted (zip-slip checked) into `workDir`; `.cab` → `expand.exe` into `workDir`; `.exe` → `Strings.DriverExeRefused`.
  - `VaultAdmin` / `IAdminBackend`: `DriverInfo AddDriver(string folder)` (Check, dedupe, zip+encrypt the folder through the existing package blob path as a `PackageEntry(Id, Name, Version: DriverVer version or "1.0", InstallerType.Zip, Hidden: true, …)`, append to `Packages` and `Drivers`, one commit, log `driver-add`); `void RemoveDriver(string packageId)` (both lists, blob deleted, log `driver-remove`); `void SetScanApp(string packageId, string? appId)`. `Commit` takes `List<DriverInfo>? drivers = null`. `AddPackage` refuses an id starting `drv-`. Server backend wraps each in `Write` like `AddPackage`.
  - Strings *(draft)*: `DriverExeRefused` = "Không nhận tệp .exe. Hãy giải nén bộ cài của hãng rồi chọn thư mục có tệp .inf."; `DriverNoDeviceInf` = "Không thấy driver máy in hoặc máy scan trong thư mục này."; `DriverNoX64` = "Driver không có phần cho Windows 64-bit."; `DriverMissingFile` = "Driver thiếu tệp {0} mà tệp .inf cần."; `DriverNotMicrosoft` = "Driver chưa được Microsoft kiểm định: tệp .cat không mang chữ ký WHQL của Microsoft."; `DriverExists` = "Driver này đã có trong kho."

- [ ] **Step 1: Write failing tests** (`DriverCheckTests`, fake `cat` delegate; INF fixtures written to temp folders with a Vietnamese/space path `Dự án 1`):
  - `Accepts_printer_inf_with_microsoft_cat` → `DriverInfo` with `PackageId == "drv-" + sha[..12]`, `Class=="Printer"`.
  - `Refuses_vendor_signed_cat` (`Microsoft:false`) → `DriverNotMicrosoft`; `Refuses_missing_source_file` → message contains the file name; `Refuses_folder_without_printer_or_image_inf` (only a `Class=USB` INF); `Refuses_inf_without_amd64`; `Companion_dot4_inf_rides_along` (its IDs appear in `HardwareIds`).
  - `DriverSource_refuses_exe`; `DriverSource_zip_slip_refused`.
  - `ReadCat_on_unsigned_file_is_not_microsoft` (real call on a plain text file named `.cat`).
  - `VaultAdminDriverTests`: `AddDriver_adds_hidden_zip_package_and_driver_info`; `AddDriver_twice_says_exists`; `RemoveDriver_removes_both_and_blob`; `AddPackage_refuses_drv_prefix`; `SetScanApp_round_trips`.
- [ ] **Step 2: Run** `dotnet test tests/Installer.Core.Tests --filter "DriverCheckTests|VaultAdminDriverTests"` → FAIL.
- [ ] **Step 3: Implement** per Interfaces.
- [ ] **Step 4: Run** the filter, then all Core + Server tests → PASS.
- [ ] **Step 5: Commit** `feat(drivers): WHQL check, driver sources, vault AddDriver/RemoveDriver`.

### Task 3: Device scan, matching, reports and aggregation

**Files:**
- Create: `src/Installer.Core/Drivers/UsbDevices.cs`, `DriverMatcher.cs`, `DriverReports.cs`
- Test: `tests/Installer.Core.Tests/Drivers/UsbDevicesTests.cs`, `DriverMatcherTests.cs`, `DriverReportsTests.cs`

**Interfaces:**
- Consumes: `IWmi.Query`, `DriverInfo`, `LogEntry`, `LogQuery`, `IAdminBackend.ReadLogs`.
- Produces:
  - `enum DeviceKind { Printer, Scanner }`; `record UsbDevice(string DeviceId, string Key, DeviceKind Kind, string Name, List<string> HardwareIds, List<string> CompatibleIds, int ErrorCode, string? Provider = null, string? DriverVer = null, string? InfName = null, string? Signer = null)` — `Key` = `USBPRINT\…` id when present, else `VID_xxxx&PID_yyyy`; `NeedsDriver => ErrorCode == 28`.
  - `static class UsbDevices { static List<UsbDevice> Scan(IWmi wmi) }` — `SELECT DeviceID, Name, PNPClass, HardwareID, CompatibleID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Present = TRUE AND DeviceID LIKE 'USB%'` plus `Win32_PnPSignedDriver` for working devices (Provider, DriverVersion, InfName, Signer); kind rules from Global Constraints (§5.1); `Class_FF` with code 28 kept only when a printer/scanner sibling has the same VID/PID (then Kind = Scanner, Name from sibling + " (scan)"); name from 1284 `MFG`/`MDL` in the hardware ID, else WMI name unless it is generic, else the unnamed strings. Any WMI failure → empty list.
  - `static class DriverMatcher { static DriverInfo? Best(UsbDevice d, IEnumerable<DriverInfo> drivers) }` (case-insensitive).
  - `static class DriverReports { static IEnumerable<LogEntry> ToLog(IEnumerable<UsbDevice> devices, Catalog c, string user, string host, string? unit, DateTimeOffset now, string stateFile); static List<DriverWantRow> Aggregate(IEnumerable<LogEntry> entries, Catalog c, DateTimeOffset now); static string Export(IEnumerable<DriverWantRow> rows, string folder, DateTimeOffset now) }` — `driver-missing` for `NeedsDriver` with no match; `driver-seen` for working devices whose `InfName` starts `oem` and whose driver is not matched in the vault; `Detail` = JSON of `UsbDevice` + unit; state file (`%ProgramData%\SecureInstaller\driver-reports.json`, key → local date) enforces once per day.
  - `record DriverWantRow(string Key, DeviceKind Kind, string Name, bool Missing /* "Chưa có driver" vs "Kho chưa có driver" */, List<string> HardwareIds, List<string> CompatibleIds, int Machines, List<string> Units, DateTimeOffset LastSeen, string? RunningVersion, string? RunningProvider)`; `record DriverWantList(int Format, DateTimeOffset Created, List<DriverWantRow> Devices)` — the export file body, `Format = 1`.
  - `static List<LogEntry> DriverReports.ReadAll(IAdminBackend admin, DateTimeOffset now)` — pages `ReadLogs` for both actions over 90 days.
  - `record DriverInstallStats(int Drivers, int Machines, Dictionary<string, List<(string Host, string? Unit)>> ByDriver)`; `static DriverInstallStats DriverReports.Installs(IEnumerable<LogEntry> driverInstallEntries, Catalog c)` — successful `driver-install` entries of all time; a machine = BIOS serial, else host; counted once per driver however often it installed; `Drivers` = drivers in the vault, `Machines` = distinct machines with at least one driver installed. `static List<LogEntry> DriverReports.ReadInstalls(IAdminBackend admin)` pages `ReadLogs(Action: "driver-install")` with no date limit.

- [ ] **Step 1: Write failing tests** with `FakeWmi` (existing fakes folder):
  - `Printer_with_code_28_found_with_1284_name` (hwid `USBPRINT\CanonLBP2900287A`, `1284_CID…MFG:Canon;MDL:LBP2900` → Name "Canon LBP2900").
  - `Working_device_without_error_not_needs_driver`; `Class_FF_alone_ignored`; Review Focus 1: `Mfp_scan_part_class_FF_joins_working_printer_sibling`; `Wmi_throwing_returns_empty`; `Unnamed_scanner_gets_placeholder_name`.
  - `DriverMatcherTests`: Review Focus 3 `Exact_hwid_beats_newer_compatible`; `Same_rank_newer_driverver_wins`; `No_match_returns_null`.
  - `DriverReportsTests`: `Missing_device_logged_once_per_day` (second call same day → nothing; next day → again); `Matched_device_not_logged_missing`; `Inbox_driver_not_logged_seen`; `Aggregate_groups_by_key_counts_machines_and_units`; `Aggregate_hides_rows_older_than_90_days_and_matched_rows`; `Missing_rows_sort_first`; `Export_writes_named_file_with_selected_rows`; `Installs_counts_distinct_machines_per_driver_and_total` (same machine twice → 1; failed install not counted; removed driver not in `ByDriver`).
- [ ] **Step 2: Run** `dotnet test tests/Installer.Core.Tests --filter "UsbDevicesTests|DriverMatcherTests|DriverReportsTests"` → FAIL.
- [ ] **Step 3: Implement** per Interfaces.
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat(drivers): USB device scan, driver ranking, missing/seen reports`.

### Task 4: Driver install through the queue

**Files:**
- Create: `src/Installer.Core/Drivers/DriverInstaller.cs`, `src/Installer.Core/Platform/DefaultPrinter.cs`
- Modify: `src/Installer.App/AppServices.cs` (queue run dispatch, report logging after scan/login), `src/Installer.Core/Errors/ErrorHelp.cs`, `src/Installer.Core/Strings.cs`
- Test: `tests/Installer.Core.Tests/Drivers/DriverInstallerTests.cs`

**Interfaces:**
- Consumes: `InstallService.ExtractAsync(repo, pkg, ws, progress, ct)` (decrypt + unzip into `ws\pkg`), `UsbDevices.Scan`, `DriverInfo`.
- Produces:
  - `interface IDriverPlatform { Task<int> AddDriverAsync(string infPath, CancellationToken ct) /* pnputil /add-driver "<inf>" /install, System32 path */; int ErrorCode(string deviceId); IReadOnlyList<(string Name, string Port)> Printers(); bool SetDefault(string printer, string port) }`
  - `sealed class DriverInstaller(IRepositorySource repo, IDriverPlatform platform, Func<TempWorkspace> workspace) { Task<InstallOutcome> InstallAsync(PackageEntry pkg, DriverInfo drv, UsbDevice device, string user, IProgress<InstallProgress> p, CancellationToken ct) }` — every INF of the package (main last), exit 0/3010 = ok; then polls `ErrorCode` every 2 s up to 60 s; still 28 → Failed with `Strings.DriverNotTaken`; printer: queue diff on a `USB` port → `SetDefault`, none → note in log; logs `driver-install` with status; workspace deleted in `finally`. Reboot when any pnputil returned 3010.
  - `DefaultPrinter.Set(string printer, string port)` per "Planner decisions › Default printer" (registry via `IRegistryWriter`-style seam so the SID path is unit-tested).
  - App: the queue receives the driver's hidden `PackageEntry`; `AppServices` run delegate routes ids where `DriverIds.IsDriver` to `DriverInstaller`; on success with `drv.ScanAppId` set and that package not installed, the app package is appended to the queue. After every scan/login, `DriverReports.ToLog` entries go through `repo.WriteLog`.
  - Strings *(draft)*: `DriverNotTaken` = "Đã cài driver nhưng thiết bị vẫn chưa nhận. Hãy rút cáp USB, cắm lại rồi bấm Cài ngay lần nữa."; `ErrorHelp` entry for it with label "Thiết bị chưa nhận driver".

- [ ] **Step 1: Write failing tests** with a fake `IDriverPlatform` and a fake repo serving a real encrypted zip:
  - `Installs_every_inf_main_last_and_sets_default_printer_on_new_usb_queue`.
  - Review Focus 4: `Pnputil_ok_but_code_28_stays_fails_without_default` (fake clock/poll delegate so the test is fast).
  - `Pnputil_error_exit_fails_and_logs`; `Exit_3010_gives_reboot_required`; `No_new_queue_no_default_logs_note`; `Workspace_deleted_after_failure`; `DefaultPrinter_writes_device_and_legacy_mode_under_user_sid`.
- [ ] **Step 2: Run** `dotnet test tests/Installer.Core.Tests --filter DriverInstallerTests` → FAIL.
- [ ] **Step 3: Implement** per Interfaces; wire `AppServices`.
- [ ] **Step 4: Run** all Core + App tests → PASS.
- [ ] **Step 5: Commit** `feat(drivers): install through the queue, default printer, reports after scan`.

### Task 5 (gate): mockups — controller, before Task 6

Draw and get the user's approval for: (a) main-screen group "Máy in, máy scan"; (b) Quản trị › "Driver" tab with "Thêm driver…", "Xóa", scan-app link; (c) Quản trị › "Thiết bị chưa có driver"; (d) Updater "Mở danh sách thiếu driver…" rows; (e) Tổng quan figure "Driver": total drivers in the vault and total machines with a driver installed (user, 2026-12-10). Record the approved layouts and any reworded *(draft)* strings in this plan under "Approved mockups" before Task 6 starts. Also run the e2e smoke of Task 4 on the dev PC with no device (no crash, no rows).

## Approved mockups (user, 2026-12-10)

PNGs in `D:\SecureInstaller-3.1-anh-duyet\10-12\` (HTML mockups in Soft UI palette, font Be Vietnam Pro). All *(draft)* strings approved as written.
- (a) `1-man-hinh-chinh-may-in-may-scan.png`: a `Raised` card with `SectionBand` "Máy in, máy scan" (printer glyph) above the software list; soft rows STT | Thiết bị ("**{name}** chưa có driver"; unnamed rows add the VID/PID in small monospace) | Loại (Máy in / Máy scan) | right: blue "Cài ngay" or grey pill "đã báo quản trị". No select-all (one action per row).
- (b) `2-quan-tri-driver.png`: tab "Driver" after the existing tabs (before "Thiết bị chưa có driver"); buttons "Thêm driver…" (blue) and "Xóa" (white), equal width; hint at right "Chỉ nhận driver có chữ ký WHQL của Microsoft · thư mục, .inf, .zip, .cab"; columns STT | select-all | Đời máy (bold) | Loại | Hãng | Phiên bản | Số mã (right) | Số máy đã cài (right, link) | Phần mềm scan (combo, "(không có)"); status line below in green. Link opens a dialog "{name} · {n} máy đã cài": STT | select-all | Tên máy | Đơn vị, buttons "Xuất CSV…" and "Đóng".
- (c) `3-quan-tri-thiet-bi-chua-co-driver.png`: unit filter left, blue "Xuất danh sách cho máy Cập nhật…" right; columns STT | select-all | Thiết bị | Loại | Trạng thái (red pill "Chưa có driver" / grey pill "Kho chưa có driver" + hint "bản x") | Mã phần cứng (monospace, ellipsis) | Số máy | Đơn vị | Thấy lần cuối (dd/MM/yyyy); status "Đã xuất {n} thiết bị vào {file}".
- (d) `4-cap-nhat-tim-driver.png`: Updater toolbar gains blue "Mở danh sách thiếu driver…"; a card "Driver thiếu · {file}" with STT | Thiết bị | Mã phần cứng | Kết quả (green pill "Đã tải" + hint "bản x · Microsoft WHQL", grey "Không tìm thấy", red "Lỗi: …", amber "Đang tìm…"); hint "Driver đã tải được đưa vào \"Xuất ra thư mục…\" cùng phần mềm." and "Hủy".
- (e) `5-tong-quan-driver.png`: Tổng quan figure card "Driver" with two numbers: "{n} tổng số driver", "{m} máy đã cài".

### Task 6: Main-screen group "Máy in, máy scan"

**Files:**
- Create: `src/Installer.App/ViewModels/DeviceRowViewModel.cs`
- Modify: `src/Installer.App/ViewModels/PackageListViewModel.cs`, `src/Installer.App/Views/PackageListView.xaml`, `src/Installer.App/AppServices.cs`
- Test: `tests/Installer.App.Tests/DeviceRowsTests.cs`

**Interfaces:**
- Consumes: `UsbDevices.Scan`, `DriverMatcher.Best`, Task 4 queue routing.
- Produces: `PackageListViewModel.Devices` (`ObservableCollection<DeviceRowViewModel>`, only `NeedsDriver` devices), `HasDevices`; `DeviceRowViewModel { string Text /* "{0} chưa có driver" */; bool CanInstall; string? Note /* "đã báo quản trị" */; IRelayCommand InstallCommand /* "Cài ngay" → queue with the driver package */ }`; rows refresh after the queue finishes and on "Quét lại".

- [ ] **Step 1: Failing tests:** `Device_with_match_shows_install`; `Device_without_match_shows_reported_note`; `No_devices_hides_group`; `Install_queues_driver_package`; `Guest_session_still_sees_group` (drivers visible to every role).
- [ ] **Step 2: Run** `dotnet test tests/Installer.App.Tests --filter DeviceRowsTests` → FAIL.
- [ ] **Step 3: Implement** the view model and XAML exactly as the approved mockup (a).
- [ ] **Step 4: Run** all App tests → PASS; render PNGs of the group (with a fake device) to the approval folder.
- [ ] **Step 5: Commit** `feat(app): printer/scanner group on the main screen`.

### Task 7: Quản trị › "Driver" tab

**Files:**
- Create: `src/Installer.App/ViewModels/AdminViewModel.Drivers.cs`
- Modify: `src/Installer.App/Views/AdminView.xaml` (new tab appended after the last tab; existing tab indices unchanged), admin package list (exclude driver packages), `src/Installer.App/ViewModels/DashboardViewModel.cs` + `Views/DashboardView.xaml` (figure "Driver": tổng số driver, tổng số máy đã cài — from `DriverReports.Installs`, loaded in the background like the scan-book figures)
- Test: `tests/Installer.App.Tests/AdminDriversTests.cs`

**Interfaces:**
- Consumes: `IAdminBackend.AddDriver/RemoveDriver/SetScanApp`, `DriverSource.Prepare`.
- Produces: `AdminViewModel.Drivers` rows (STT, tick, name, loại "Máy in"/"Máy scan", Provider, version, số mã phần cứng, scan app, **"Số máy đã cài"** — clicking the number opens a dialog listing host + unit, STT + select-all, via `Dim.While`), `AddDriverCommand` (picker: folder or file `.inf;.zip;.cab`, through `Dim.While`), `RemoveDriversCommand` (ticked rows, asks first), `ScanApp` combo (packages of the vault, "(không có)").

- [ ] **Step 1: Failing tests:** `Add_driver_appends_row_and_reports_status`; `Add_exists_shows_message`; `Remove_asks_then_removes_ticked`; `Package_list_excludes_driver_packages`; `Select_all_ticks_every_row`; `Installed_count_column_from_logs`; `Dashboard_shows_driver_and_machine_totals`.
- [ ] **Step 2: Run** `dotnet test tests/Installer.App.Tests --filter AdminDriversTests` → FAIL.
- [ ] **Step 3: Implement** per mockup (b).
- [ ] **Step 4: Run** all App tests → PASS; render PNGs.
- [ ] **Step 5: Commit** `feat(admin): Driver tab`.

### Task 8: Quản trị › "Thiết bị chưa có driver"

**Files:**
- Create: `src/Installer.App/ViewModels/AdminViewModel.MissingDrivers.cs`
- Modify: `src/Installer.App/Views/AdminView.xaml` (tab appended)
- Test: `tests/Installer.App.Tests/AdminMissingDriversTests.cs`

**Interfaces:**
- Consumes: `DriverReports.ReadAll`, `Aggregate`, `Export`.
- Produces: rows loaded on opening the tab (background, busy indicator), columns STT, tick, thiết bị, loại, nhãn ("Chưa có driver" pill first / "Kho chưa có driver" + running version), mã phần cứng, số máy, đơn vị, lần thấy gần nhất; `UnitFilterBox` filter like other lists; `ExportCommand` "Xuất danh sách cho máy Cập nhật…" (folder picker, ticked rows, status shows the file name).

- [ ] **Step 1: Failing tests:** `Rows_sorted_missing_first`; `Export_uses_ticked_rows_only`; `Export_with_nothing_ticked_disabled`; `Unit_filter_limits_rows`.
- [ ] **Step 2: Run** `dotnet test tests/Installer.App.Tests --filter AdminMissingDriversTests` → FAIL.
- [ ] **Step 3: Implement** per mockup (c).
- [ ] **Step 4: Run** → PASS; render PNGs.
- [ ] **Step 5: Commit** `feat(admin): devices without a driver list and export`.

### Task 9: Updater fetch + admin import of drivers

**Files:**
- Create: `src/Installer.Updater/Drivers/UpdateCatalog.cs`, `src/Installer.Updater/Drivers/DriverFetch.cs`
- Modify: `src/Installer.Updater/ViewModels/MainViewModel.cs`, its view, `src/Installer.Core/Updates/UpdateImporter.cs`
- Test: `tests/Installer.Updater.Tests/UpdateCatalogTests.cs`, `DriverFetchTests.cs`, `tests/Installer.Core.Tests/Updates/UpdateImporterDriverTests.cs`

**Interfaces:**
- Consumes: `DriverWantList`, `DriverCheck.Check`, `DriverSource.Prepare`, `UpdateBundle.Write`, `IAdminBackend.AddDriver`.
- Produces:
  - `record CatalogHit(Guid UpdateId, string Title, string Products, DateTime? Date, string? Version)`; `static class UpdateCatalog { static List<CatalogHit> ParseSearch(string html); static string? ParseDownloadUrl(string html); static Uri? SafeDownloadUri(string url) }` (host allowlist + https rewrite).
  - `sealed class DriverFetch(HttpClient http, string downloadDir) { Task<DriverFetchResult> FetchAsync(DriverWantRow row, CancellationToken ct) }` — tries hardware IDs then compatible IDs; keeps hits whose Products mention Windows 10 or 11 and whose title has no `ARM64`/`x86`-only marker; prefers `RunningVersion`, else newest date; downloads the .cab, checks its Authenticode (valid), expands, `DriverCheck.Check`, and requires the wanted ID in `HardwareIds`; `DriverFetchResult(string State /* "Đã tải" | "Không tìm thấy" | "Lỗi: …" */, string? Folder, DriverInfo? Info)`.
  - Export: each fetched driver = folder zipped as an `UpdateItem` with `Kind = "Driver"`, `Source = "driver:" + row.Key`, `Version` = DriverVer version, `Signer` = cat signer.
  - `UpdateImporter`: items with `Kind == "Driver"` → extract to workspace → `admin.AddDriver` (no mapping dialog); `DriverExists` counts as a note, other refusals as skipped with their message.

- [ ] **Step 1: Failing tests** (HTML fixtures in the test project, no network; `HttpMessageHandler` fake):
  - `ParseSearch_reads_rows`; `ParseDownloadUrl_reads_first_file`; `SafeDownloadUri_rewrites_http_and_refuses_other_hosts`.
  - `Fetch_prefers_running_version`; `Fetch_falls_back_to_compatible_id`; `Fetch_nothing_found_says_khong_tim_thay`; Review Focus 5: `Fetch_vendor_signed_cat_is_error` and `Fetch_models_without_wanted_id_is_error`.
  - `UpdateImporterDriverTests`: `Driver_item_added_without_mapping`; `Existing_driver_is_note`; `Vendor_signed_driver_skipped`.
- [ ] **Step 2: Run** `dotnet test tests/Installer.Updater.Tests --filter "UpdateCatalogTests|DriverFetchTests"` and `dotnet test tests/Installer.Core.Tests --filter UpdateImporterDriverTests` → FAIL.
- [ ] **Step 3: Implement** per Interfaces; Updater UI per mockup (d) (button "Mở danh sách thiếu driver…", one row per device with its state, runs automatically after opening, cancellable).
- [ ] **Step 4: Run** all Updater + Core tests → PASS; render PNGs.
- [ ] **Step 5: Commit** `feat(capnhat): fetch missing drivers from the Microsoft Update Catalog; import Kind Driver`.

### Task 10: Docs and checklist

**Files:**
- Modify: `docs/HUONG-DAN-MAY-CHU.md` (new section "Driver máy in, máy scan": the full loop of §5.5), `docs/e2e-server-checklist.md` (driver steps with a real USB printer, e.g. Canon LBP 2900: plug → row → Cài ngay → default printer → print test page; unplug a driverless one → appears in "Thiết bị chưa có driver" → export → Updater → import), `CLAUDE.md` (architecture bullet for drivers + plan 3b link), `docs/superpowers/backlog-3b.md` (decisions, deferred: cách b vendor certs, x86/ARM stripping, background auto-install, network printers).

- [ ] **Step 1:** Write the sections.
- [ ] **Step 2:** `dotnet build` and full `dotnet test` → all PASS (record counts).
- [ ] **Step 3: Commit** `docs: driver guide, e2e steps, plan 3b decision log`.
