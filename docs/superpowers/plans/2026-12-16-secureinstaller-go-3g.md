# Plan 3g — Tab "Gỡ", "Công dụng", driver ký bởi hãng Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Remove any program of the PC from one tab "Gỡ" (vault packages by their own route, others through BCU without a window), show a one-line "Công dụng" under every package, and accept printer/scanner drivers signed by their maker, not only WHQL.

**Architecture:** Core gets a list of visible HKLM Uninstall rows (`InstalledAppsScanner.ListVisible`) and `UninstallService.RemoveProgramAsync`; the App adds a third tab to `PackageListViewModel` with its own rows and a Soft UI confirm dialog, both running through the existing queue. `PackageEntry.Description` travels like `UpdateSource` (manifest → draft → entry, inherited by new versions). `DriverCheck` accepts a valid vendor signature and records the signer's thumbprint in `DriverInfo`; install, repair and the exported CAI-DRIVER.cmd trust exactly that certificate for the time of the install.

**Tech Stack:** .NET 8 WPF (CommunityToolkit.Mvvm), xUnit, PowerShell 5.1, BCU-console 6.3.0, certutil, pnputil.

**Spec:** user decisions of 2026-12-16 (decision log `docs/superpowers/backlog-3g.md`), approved mockups `D:\SecureInstaller-3.1-anh-duyet\16-12\mau-27a-tab-go.png`, `mau-27b-hoi-go-nhieu.png`, `mau-27c-tab-tat-ca-khong-con-go.png`, `mau-27d-cong-dung.png`.

## Global Constraints

- All UI strings Vietnamese, verbatim as below. Reply/commit rules from `CLAUDE.md`.
- Tab labels: "Tất cả phần mềm", "Bộ cài đặt", "Gỡ" (in that order).
- Gỡ tab info band: **"Mọi phần mềm đang có trên máy."** + " Phần mềm \"Trong kho\" gỡ theo cách của gói (script gỡ nếu có); phần mềm khác gỡ ngầm rồi dọn file, registry còn sót."
- Gỡ tab columns: "STT", "Phần mềm · N trên máy", "Phiên bản", "Dung lượng", "Ngày cài", "Thao tác"; tag "Trong kho"; row button "Gỡ"; search placeholder "Tìm phần mềm trên máy…"; footer "Đã chọn: a, b", "Bỏ chọn", "Gỡ N phần mềm đã chọn" (disabled with no tick: "Gỡ phần mềm đã chọn").
- Confirm dialog: title "Gỡ N phần mềm khỏi máy?" (N = 1: "Gỡ <tên> khỏi máy?"), subtitle "Gỡ ngầm từng phần mềm, rồi dọn file và registry còn sót.", list name + version, warning box "Không hoàn tác được. Dữ liệu người dùng tạo ra (tài liệu, file tải về) không bị xóa.", buttons "Hủy" and red "Gỡ N phần mềm" (N = 1: "Gỡ").
- No crack highlight and no protected list in the Gỡ tab (user, 2026-12-16). SecureInstaller's own row is never listed.
- Progress text while removing: "Đang gỡ…", then "Đang dọn file còn sót…" — never "Đang chạy script" for an uninstall.
- BCU never shows a window or a taskbar button.
- "Tất cả phần mềm": an installed, current row shows "—" in Thao tác (no Gỡ button).
- Công dụng: editor label "Công dụng" with hint "(một dòng ngắn, hiện dưới tên)"; list line "Phiên bản X · <công dụng>" (without công dụng: "Phiên bản X" as today), one line, ellipsis, full text in the tooltip.
- Driver tab marks a maker-signed driver with the pill "Chữ ký hãng".
- Every list: STT + select-all; secondary buttons not blue; headers exactly over values; every dialog through `Views.Dim.While`; Esc closes the dialog.
- Never run a vendor .exe in the driver flow, never `pnputil /export-driver`. The trusted certificate is added to `LocalMachine\TrustedPublisher` only when absent and removed afterwards only when this run added it.

## Review Focus

- A program whose uninstaller fails or is cancelled midway → the row stays in the list after the queue, the queue shows the failure with "Xem cách khắc phục"; the log has one "uninstall" entry. Test in Task 2 (`RemoveProgram_logs_failure_once`).
- Two Uninstall rows with the same DisplayName (32- and 64-bit) → both listed, each removes only its own key. Test in Task 1 (`ListVisible_keeps_both_views`).
- Missing `EstimatedSize`/`InstallDate` or junk values (`InstallDate = "0"`) → empty cell, no crash. Test in Task 1 (`ListVisible_reads_bad_size_and_date_as_null`).
- A maker-signed driver whose INFs are signed by two different makers → refused. Test in Task 5 (`Check_refuses_two_vendor_signers`).
- Certificate already in TrustedPublisher before the install → still there afterwards. Test in Task 5 (`Trust_keeps_a_certificate_that_was_there`).

---

### Task 1: Core list of programs on the PC

**Files:**
- Modify: `src/Installer.Core/Versioning/InstalledAppsScanner.cs`
- Test: `tests/Installer.Core.Tests/Versioning/InstalledAppsScannerTests.cs`

**Interfaces:**
- Produces: `InstalledApp` gains optional trailing `string? Publisher = null, long? SizeKb = null, DateOnly? InstallDate = null`. `public IReadOnlyList<InstalledApp> InstalledAppsScanner.ListVisible()` — HKLM 64 + 32 Uninstall rows with a DisplayName, `SystemComponent != 1`, no `ParentKeyName` (updates/patches), not SecureInstaller's own row (DisplayName starts with "SecureInstaller", case-insensitive), sorted by DisplayName (culture `vi-VN`, case-insensitive).

- [ ] **Step 1: Failing tests** with the fake registry: `ListVisible_skips_hidden_patches_and_self` (rows: "7-Zip", SystemComponent=1 row, row with ParentKeyName, "SecureInstaller" → only "7-Zip"); `ListVisible_keeps_both_views` (same name in 64 and 32 → 2 rows, `Is64Bit` true/false); `ListVisible_reads_size_date_publisher` (`EstimatedSize` DWORD 6144 → `SizeKb` 6144, `InstallDate "20261216"` → `new DateOnly(2026,12,16)`, `Publisher "Igor Pavlov"`); `ListVisible_reads_bad_size_and_date_as_null` (`InstallDate "0"`, size missing → nulls).
- [ ] **Step 2:** `dotnet test tests/Installer.Core.Tests --filter InstalledAppsScannerTests` → the new tests fail to compile.
- [ ] **Step 3:** Implement; reuse the existing row reader that `SnapshotMachineKeys`/`FindByKey` use, adding the three values.
- [ ] **Step 4:** Same command → PASS, and the whole Core suite still passes.
- [ ] **Step 5:** Commit `feat: list the programs of the PC for the Gỡ tab`.

### Task 2: Removing a program outside the vault, without a window

**Files:**
- Modify: `src/Installer.Core/Install/UninstallService.cs`, `src/Installer.Core/Install/ScriptRunner.cs` (only if the progress text cannot be set from the caller)
- Test: `tests/Installer.Core.Tests/Install/UninstallServiceTests.cs`

**Interfaces:**
- Consumes: `InstalledApp` from Task 1.
- Produces: `public Task<InstallOutcome> UninstallService.RemoveProgramAsync(InstalledApp row, string username, HardwareInfo hw, IProgress<InstallProgress> progress, CancellationToken ct)` — same as `RemoveEntryAsync` (shared private body) with timeout 1800 s and a log entry `action "uninstall"`, `PackageId = row.DisplayName`, `PackageVersion = row.DisplayVersion`.

- [ ] **Step 1: Failing tests:** `RemoveProgram_logs_one_entry_named_by_the_program` (fake BCU success, key gone → one log entry, `PackageId == "WinRAR 7.01 (64-bit)"`, Status Success, message `Strings.Uninstalled`); `RemoveProgram_logs_failure_once` (key stays → Failed, `Strings.UninstallIncomplete`, exactly one entry); `Bcu_progress_never_says_script` (every reported `InstallProgress.Message` during `RemoveEntryAsync`/`RemoveProgramAsync` is "Đang gỡ…" or "Đang dọn file còn sót…").
- [ ] **Step 2:** Run `--filter UninstallServiceTests` → FAIL.
- [ ] **Step 3:** Implement. In `RunBcuAsync` give ScriptRunner a progress that replaces its "Đang chạy script" with "Đang gỡ…"; report "Đang dọn file còn sót…" while `WaitGoneAsync` runs. In `go-bcu.ps1` start BCU hidden: `$p = Start-Process -FilePath <bcu> -ArgumentList ... -WindowStyle Hidden -Wait -PassThru; exit $p.ExitCode` (paths quoted as today, non-ASCII safe).
- [ ] **Step 4:** Run → PASS.
- [ ] **Step 5: VM check (SI-CL1):** remove 7-Zip from the old Gỡ button with the new build; watch the taskbar with `chup.ps1` every 2 s during the run → no BCU window or button. If one still flashes, add BCU's `/Q /U` + a hidden-window switch it documents (`BCU-console help`) and record the finding in `backlog-3g.md`.
- [ ] **Step 6:** Commit `fix: BCU uninstalls run without a window and say "Đang gỡ…"`.

### Task 3: Tab "Gỡ" (mockups 27a, 27b, 27c)

**Files:**
- Create: `src/Installer.App/ViewModels/RemoveTabViewModel.cs` (rows, search, ticks), `src/Installer.App/ViewModels/ConfirmRemoveViewModel.cs`, `src/Installer.App/Views/ConfirmRemoveView.xaml(.cs)`
- Modify: `src/Installer.App/ViewModels/PackageListViewModel.cs`, `src/Installer.App/Views/PackageListView.xaml`, `src/Installer.App/Views/DialogWindow.xaml` (DataTemplate), `src/Installer.App/AppServices.cs` (~866–900)
- Test: `tests/Installer.App.Tests/RemoveTabViewModelTests.cs`

**Interfaces:**
- Consumes: `ListVisible()` (Task 1), `RemoveProgramAsync` (Task 2), existing `UninstallAsync`, `RunQueue`, `ShowDialog`.
- Produces: `PackageListViewModel.Tab` enum `ListTab { All, Bundles, Remove }` replacing `bool ShowBundles` (keep `ShowBundles => Tab == ListTab.Bundles` for existing bindings), command `ShowRemoveTabCommand`, property `RemoveTab` (`RemoveTabViewModel`, built on first open and after every queue). New constructor arguments on `PackageListViewModel`: `Func<IReadOnlyList<InstalledApp>> listPrograms` and `Func<InstalledApp, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> removeProgram`. `RemoveRow`: `App` (InstalledApp), `Package` (PackageEntry? — the newest vault package whose `FindForPackage` holds this exact key), `IsInVault`, `Name`, `Publisher`, `Version`, `SizeText` ("6 MB", "410 MB", "1,2 GB"; null size → ""), `DateText` ("dd/MM/yyyy"), `IsSelected`, `Stt`.

- [ ] **Step 1: Failing tests:** `Remove_tab_lists_programs_with_vault_tag` (fake programs + catalog with 7-Zip → 7-Zip row `IsInVault`, WinRAR not); `Search_filters_by_name_or_publisher_ignoring_marks` ("winrar", "igor" each find one row; "Go tieng" finds "Gõ tiếng"); `Batch_label_counts_ticks` (2 ticks → "Gỡ 2 phần mềm đã chọn", footer "Đã chọn: Internet Download Manager, WinRAR 7.01 (64-bit)"); `Confirm_lists_names_and_versions` (dialog VM rows, title "Gỡ 2 phần mềm khỏi máy?", button "Gỡ 2 phần mềm"; one row → "Gỡ WinRAR 7.01 (64-bit) khỏi máy?" / "Gỡ"); `Vault_row_uses_package_route_other_uses_bcu` (queue run calls `uninstall` for 7-Zip with its matches and `removeProgram` for WinRAR); `Cancelled_confirm_starts_nothing`; `Remove_tab_rebuilt_after_queue` (after the queue's done callback `listPrograms` is called again); `All_tab_installed_row_has_no_uninstall` (installed current row: no visible action, `ActionDash` true).
- [ ] **Step 2:** `dotnet test tests/Installer.App.Tests --filter "RemoveTabViewModelTests"` → FAIL.
- [ ] **Step 3:** Implement the view models. Queue items for programs outside the vault are synthetic `PackageEntry` (Id `"khac:" + (Is64Bit ? "64|" : "32|") + KeyName`, Name = DisplayName, Version = DisplayVersion ?? "", other fields empty/default); the run delegate picks `uninstall(pkg, matches)` or `removeProgram(app)` per item. Title of the queue: `UninstallQueueTitle`, running text `QueueInstallViewModel.UninstallRunningText`. The tab and its buttons follow `IsLocked` like the install buttons; the tab is shown when `CanInstall`. `StartUninstall` from the All tab and its `_confirm` text go away; the row's `UninstallCommand` and the Gỡ button in `PackageListView.xaml` (line ~390) are deleted and the cell shows "—" (Muted) for an installed current row, per 27c.
- [ ] **Step 4:** XAML per 27a/27b: third `SegTab` "Gỡ"; search `TextBox` right of the tabs (only on the Gỡ tab); info band (`AccentSoft` background, bold first sentence); `SoftList` + `TickRow` with the column widths shared by header and rows; red row button = a `DangerSoft` style (Danger text on DangerBg) added to `Themes/Theme.xaml` if none exists; footer "Bỏ chọn" (SecondaryButton) + red filled batch button of equal width. Dialog: `Raised` card, list in a `Card` box, warning box Warn on WarnBg, "Hủy" SecondaryButton, red filled "Gỡ …", Esc = Hủy.
- [ ] **Step 5:** Wire in `AppServices` (`apps.ListVisible`, `(row, pr, ct) => uninstallService.RemoveProgramAsync(row, session.Username ?? "Khách", report.Hardware, pr, ct)` — use the same username expression the install delegate uses).
- [ ] **Step 6:** Run App tests → PASS; whole App suite green.
- [ ] **Step 7:** Render the Gỡ tab, the confirm box and the All tab (existing screenshot harness, made-up data) to `D:\SecureInstaller-3.1-anh-duyet\16-12\that-27*.png`; compare with the mockups.
- [ ] **Step 8:** Commit `feat: tab "Gỡ" removes any program of the PC`.

### Task 4: "Công dụng" (mockup 27d)

**Files:**
- Modify: `src/Installer.Core/Model/Catalog.cs`, `src/Installer.Core/Vault/PackageBuilder.cs` (`ManifestDto.Description`, json `description`), `src/Installer.Core/Vault/PackageDraft.cs`, `src/Installer.Core/Vault/VaultAdmin.cs` (~106, inherit), `src/Installer.App/ViewModels/PackageEditorViewModel.cs` (~250), `src/Installer.App/Views/PackageEditorView.xaml`, `src/Installer.App/ViewModels/PackageRowViewModel.cs`, `src/Installer.App/Views/PackageListView.xaml`, `RemoveRow` (Task 3)
- Test: `tests/Installer.Core.Tests/Vault/PackageBuilderTests.cs`, `tests/Installer.App.Tests/PackageRowViewModelTests.cs`

**Interfaces:**
- Produces: `PackageEntry.Description` (`string?`, last parameter, `JsonIgnore WhenWritingNull`); `PackageDraft.Description` (`string?`, null = keep the stored value, "" = clear); `PackageRowViewModel.SubLine` = `"Phiên bản {v}"` or `"Phiên bản {v} · {Description}"`; `RemoveRow.SubLine` = Publisher only (user, 2026-12-16: no "Công dụng" in the Gỡ tab).

- [ ] **Step 1: Failing tests:** `Manifest_description_reaches_the_entry` (manifest `"description": "Gõ tiếng Việt"` → entry.Description); `New_version_inherits_description`; `Empty_description_clears_it`; `Old_catalog_without_description_reads_null`; `SubLine_shows_version_and_description` ("Phiên bản 4.6.2 · Gõ tiếng Việt"; null → "Phiên bản 4.6.2").
- [ ] **Step 2:** Run the two test classes → FAIL.
- [ ] **Step 3:** Implement through the same path `UpdateSource` takes (PackageDraft.cs lines 16, 41, 76, 146; PackageBuilder.cs 39, 117; VaultAdmin.cs 106). Editor: one `TextBox` "Công dụng" with the hint, beside "Tên hiển thị" (two equal columns), MaxLength 80. List: `TextBlock` `TextTrimming="CharacterEllipsis"`, `TextWrapping="NoWrap"`, ToolTip = the full SubLine.
- [ ] **Step 4:** Run → PASS; Core + App suites green.
- [ ] **Step 5:** Render the list and the editor to `that-27d*.png`.
- [ ] **Step 6:** Commit `feat: one-line "Công dụng" under every package`.

### Task 5: Drivers signed by their maker

**Files:**
- Modify: `src/Installer.Core/Drivers/DriverCheck.cs`, `src/Installer.Core/Drivers/DriverModel.cs`, `src/Installer.Core/Drivers/DriverInstaller.cs`, `src/Installer.Core/Drivers/DriverExport.cs`, `src/Installer.Core/Strings.cs` (line 120), Driver tab XAML/VM (`AdminViewModel.Drivers.cs` + its view), `tests/Installer.Core.Tests/Fakes` (fake driver platform)
- Create: `src/Installer.Core/Platform/TrustedPublisher.cs`
- Test: `tests/Installer.Core.Tests/Drivers/DriverCheckTests.cs`, `DriverInstallerTests.cs`, `DriverExportTests.cs`, `Platform/TrustedPublisherTests.cs`

**Interfaces:**
- Produces:
  - `CatSignature` gains `string? Thumbprint = null` (leaf SHA-1 thumbprint, upper hex) and keeps `Microsoft`.
  - `DriverInfo` gains last parameter `string? VendorThumbprint = null` (null = WHQL); `bool DriverInfo.VendorSigned => VendorThumbprint != null`.
  - `DriverCheck.Check`: accepts when every INF's .cat is Microsoft, or every one is `Valid` and all leaf thumbprints are equal (then `VendorThumbprint` = it). Unsigned/invalid → `Strings.DriverUnsigned` = "Driver không có chữ ký hợp lệ: tệp .cat chưa được ký hoặc chữ ký đã hỏng." (replaces `DriverNotMicrosoft`; a missing `CatalogFile.NTamd64` also gives it). Mixed signers → `Strings.DriverTwoSigners` = "Driver có nhiều chữ ký khác nhau: mỗi driver chỉ nhận một hãng ký.".
  - `public sealed class TrustedPublisher : IDisposable` with `static TrustedPublisher? Add(string folder, string thumbprint, X509Store? store = null)` — finds a `*.cat` (top level of `folder`) whose signer certificate has that thumbprint, adds it to `LocalMachine\TrustedPublisher` only if absent, `Dispose` removes it only if added; null when no .cat carries it.
  - `IDriverPlatform.Trust(string folder, string thumbprint)` returning `IDisposable?` (Windows: `TrustedPublisher.Add`; fake records calls).
- [ ] **Step 1: Failing tests:** `Check_accepts_vendor_signed_and_keeps_thumbprint` (fake `cat` returns Valid, not Microsoft, Thumbprint "AB…" → `VendorThumbprint == "AB…"`); `Check_still_accepts_whql_with_null_thumbprint`; `Check_refuses_unsigned` (`Strings.DriverUnsigned`); `Check_refuses_two_vendor_signers`; `Install_trusts_vendor_cert_around_pnputil` (fake platform: Trust called before the first AddDriverAsync, disposed after the last AddDriverAsync/ForceDriver, also on failure); `Install_of_whql_driver_trusts_nothing`; `Install_fails_when_no_cat_carries_the_thumbprint` (Trust returns null → Failed, `Strings.DriverSignerChanged` = "Chữ ký của driver đã đổi so với lúc đưa vào kho: không cài."); `Trust_keeps_a_certificate_that_was_there` and `Trust_removes_what_it_added` (a `X509Store` on `CurrentUser\SecureInstallerTest` store name, a test self-signed cert, cleaned in finally); `Export_writes_cert_and_certutil_lines_for_vendor_driver` (folder holds `chu-ky-hang.cer`; script contains `certutil -store TrustedPublisher <thumb>`, `-addstore TrustedPublisher "chu-ky-hang.cer"` and `-delstore TrustedPublisher <thumb>` only when this run added it; a WHQL export has none of them).
- [ ] **Step 2:** Run the four test classes → FAIL.
- [ ] **Step 3:** Implement. `ReadCat` fills `Thumbprint` from the leaf it already reads. `DriverInstaller.RunAsync`: after `ExtractAsync` and before `AddAsync`, when `drv.VendorThumbprint` is set `using var trust = platform.Trust(dir, thumb)`; null → the failed outcome above. `DeviceRepair` needs nothing: it reinstalls through `DriverInstaller.ReinstallAsync`. `DriverExport`: write the signer certificate (DER) as `chu-ky-hang.cer` beside CAI-DRIVER.cmd, and in `InstallScript` before the INF loop `certutil -store TrustedPublisher <thumb> >nul 2>&1 || (certutil -addstore TrustedPublisher "%~dp0chu-ky-hang.cer" >nul && set "SI_TRUST=1")`, after it `if defined SI_TRUST certutil -delstore TrustedPublisher <thumb> >nul` (every exit path after `:run`). Keep the script ASCII.
- [ ] **Step 4:** Driver tab: pill "Chữ ký hãng" (Warn colours) after the driver name when `VendorSigned`; WHQL rows unchanged. Render to `that-27e-driver.png`.
- [ ] **Step 5:** Run Core + App suites → PASS.
- [ ] **Step 6: VM check (SI-CL1, clean checkpoint):** add the Canon LBP 243dw folder through Quản trị › Driver → accepted with "Chữ ký hãng"; export it, run CAI-DRIVER.cmd on SI-CL1 → pnputil adds the driver (exit 0 or 259), afterwards `certutil -store TrustedPublisher <thumb>` finds nothing. No real printer: install-on-device stays checklist item 13.
- [ ] **Step 7:** Commit `feat: accept printer/scanner drivers signed by their maker`.

### Task 6: Packager `add-driver` and the 1.0 vault script

**Files:**
- Modify: `src/Installer.Packager/Args.cs`, `src/Installer.Packager/Program.cs`, `build/tao-kho-1.0.ps1`
- Test: `tests/Installer.Core.Tests/Packager/ArgsTests.cs`

**Interfaces:**
- Consumes: `VaultAdmin.AddDriver(string folder, Func<string, CatSignature>? cat = null)`, `DriverSource.Prepare(picked, workDir)`, Task 4 manifest field `description`.
- Produces: CLI `SecureInstaller.Packager add-driver <root> <folder|zip> --user <admin>` → prints "Đã thêm driver <Name> (<PackageId>)"; refusal → exit 1 with the `UserMessageException` text.

- [ ] **Step 1: Failing test:** `Add_driver_cli_adds_a_driver` (init; `add-driver` with the test driver folder the DriverCheck tests already build and a fake-signed `cat` seam if the CLI test needs it — otherwise assert the refusal text `Strings.DriverUnsigned` and exit 1 for an unsigned folder).
- [ ] **Step 2:** Run `--filter ArgsTests` → FAIL.
- [ ] **Step 3:** Implement the case next to `show-all` (usage line too; `Args.cs` without BOM).
- [ ] **Step 4:** Run → PASS.
- [ ] **Step 5:** `tao-kho-1.0.ps1`: delete step 6 (driver script packages); add a `description` to each manifest from this table; after `import-units` run `add-driver` for `$Drivers\driver-canon-lbp243\scripts\driver` and `$Drivers\driver-ricoh-sp230dnw\scripts\driver`:

  | Package | description |
  |---|---|
  | 7-Zip | Nén, giải nén file (zip, rar, 7z) |
  | Google Chrome | Trình duyệt web |
  | Microsoft Edge | Trình duyệt web của Windows |
  | LibreOffice | Soạn văn bản, bảng tính, trình chiếu |
  | UniKey | Gõ tiếng Việt |
  | RustDesk | Điều khiển máy tính từ xa |
  | TeamViewer | Điều khiển máy tính từ xa |
  | VGCASignService | Ký số văn bản bằng chứng thư số |
  | Bit4id xPKI | Nhận USB token chữ ký số |
  | NAPS2 | Quét tài liệu từ máy scan ra PDF |
  | Kaspersky Network Agent | Nối máy về máy chủ quản lý Kaspersky (KSC) |
  | Kaspersky Endpoint Security | Diệt virus, bảo vệ máy |

  The office packages come from `samples/office-installers.json` via `fetch-demo-installers`: add the description there per id, or pass it in the manifest the script writes — whichever path already builds that manifest.
- [ ] **Step 6:** Run the script on a temp root (`D:\SI-test-3g\kho`, password Demo@2026, KSC address `ksc.test`) → 12 packages + 2 drivers, `list` shows the descriptions, Driver tab shows both with "Chữ ký hãng".
- [ ] **Step 7:** Commit `feat: packager add-driver; the 1.0 vault gets descriptions and the Canon/Ricoh drivers`.

### Task 7: Docs and wrap-up

- [ ] Record in `docs/superpowers/backlog-3g.md` the VM findings (BCU window, vendor driver) and in `CLAUDE.md` the Gỡ tab, Công dụng and maker-signed drivers (replace "Microsoft only" wording in the drivers paragraph).
- [ ] Full test run: `dotnet test` (Core, App, Server, Updater) green.
- [ ] Show the user the rendered `that-27*.png` screens; no build or release before approval.
- [ ] Commit `docs: plan 3g notes`.
