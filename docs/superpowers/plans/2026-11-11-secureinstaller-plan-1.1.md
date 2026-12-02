# SecureInstaller — Plan 1.1: Hardening + UX

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close the remaining same-user→elevated escalation gaps, prepare the key seam for Plan 2, and rebuild the UX. The UX work covers a scan-report redesign with re-view and history, package icons, multi-select and bundle installs, uninstall, and a smaller build.

**Architecture:** Extends Plan 1 without changing its layering. Core stays WPF-free; the App ViewModels take delegates; Windows sources sit behind interfaces. New data is added as **trailing optional record parameters**, so Plan 1 JSON (catalog format 1, logs) still deserializes. `InstallViewModel` is replaced by `QueueInstallViewModel`; a single install is a queue of one.

**Tech Stack:** Unchanged — .NET 8 `net8.0-windows`, WPF, CommunityToolkit.Mvvm 8.2.2, Konscious Argon2 1.3.1, System.Management 8.0.0, ServiceController 8.0.1, xUnit 2.9.2. No new packages: the PNG encoder is hand-written over `System.IO.Compression.ZLibStream`.

**Spec:** [docs/spec-1.1.md](../../spec-1.1.md). All assumptions in it were approved by the user on 2026-11-11. Also read [docs/spec.md](../../spec.md) and the Plan 1 decision log in [docs/superpowers/backlog-plan-1.1.md](../backlog-plan-1.1.md), section E.

## Global Constraints

- Everything in Plan 1's Global Constraints still holds. That includes the existing `Strings.*` values, the verdict/version labels, the crypto parameters, and "quote all paths; Vietnamese/space paths must work".
- Record additions must be **trailing parameters with defaults**. Never reorder existing positional parameters, because old vault JSON must still load.
- New `Strings` constants (verbatim):
  - `IoError` = `"Không đọc/ghi được dữ liệu. Hãy kiểm tra USB hoặc ổ đĩa."`
  - `AccessDenied` = `"Không đủ quyền truy cập."`
  - `UnsafePath` = `"Đường dẫn đích không an toàn."`
  - `WorkspaceUnsafe` = `"Không tạo được thư mục làm việc an toàn."`
  - `Unexpected` = `"Đã xảy ra lỗi không mong muốn."`
  - `ReadOnlyNotice` = `"Kho chỉ đọc — nhật ký được lưu tạm trên máy này"`
  - `VaultInfo` = `"Kho phiên bản {0} · cập nhật {1:dd/MM/yyyy}"`
  - `NoUninstall` = `"Gói này không hỗ trợ gỡ tự động"`
  - `NotInVault` = `"Không có trong kho"`
- Queue status texts (verbatim):
  - `"Đang chờ"`
  - `"Đang cài"`
  - `"Đang gỡ"`
  - `"Thành công"`
  - `"Cần khởi động lại"`
  - `"Lỗi"`
  - `"Đã hủy"`
  - `"Đã bỏ qua"`
- Queue header: `"Gói {i}/{n}"`. Multi-install button: `"Cài các mục đã chọn ({n})"`.
- Peripheral category labels (verbatim): `KeyboardMouse`→`"Bàn phím & chuột"`, `UsbStorage`→`"Lưu trữ USB"`, `Printer`→`"Máy in"`, `Camera`→`"Camera"`, `Bluetooth`→`"Bluetooth"`, `Audio`→`"Âm thanh"`, `Other`→`"Khác"`.
- Workspace base: `%ProgramData%\SecureInstaller\work`. Fallback log dir stays `%ProgramData%\SecureInstaller\logs`. Install marker key: `HKLM\SOFTWARE\SecureInstaller\Installed\<id>` with values `Version` (string) and `InstalledAt` (ISO-8601 string), Registry64.
- **Never execute or load anything sourced from HKCU** (UninstallString, QuietUninstallString, DisplayIcon) while elevated.
- Icon: PNG, at most `24 * 1024` bytes, rendered 48×48.
- Build output: `SecureInstaller\` total ≤ 120 MB; publish with `-p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none --self-contained -r win-x64`, and **without** `IncludeNativeLibrariesForSelfExtract`.
- UI tasks (10, 11, 13): the implementer **must load the `frontend-design` skill** before writing XAML.

## Review Focus

1. **A Plan 1 vault (catalog format 1, no DocsKeyB64/BlobSize/Bundles, logs without ScanReportJson) must open, install and show docs unchanged.** Covered by tests in Task 3 and Task 5.
2. **Elevated vs non-elevated behaviour diverges.** Tests run non-elevated; production is elevated. The elevation decision must be injectable (`Func<bool> isElevated`) so both branches are unit-tested. Covered in Task 1.
3. **Queue edge cases:** cancel mid-item, a failed item followed by more items, and an empty selection. Covered in Task 11.
4. **Junction checks with not-yet-existing ancestors:** only existing ancestors are checked, and a missing directory chain must still be creatable. Covered in Task 2.
5. **HKCU-only uninstall/icon data is never used.** Covered in Tasks 6, 7 and 8.

---

## File Structure (new or changed)

```
src/Installer.Core/
  Strings.cs                              + new constants
  Errors/ErrorText.cs                     ForUser(Exception) → string
  Errors/Exceptions.cs                    UnsafePathException, WorkspaceUnsafeException
  Platform/SafePath.cs                    EnsureNoReparseAncestors
  Platform/SecureDirectory.cs             CreateProtected(path, isElevated) — shared by workspace + fallback logs
  Platform/IRegistryWriter.cs, RegistryWriter.cs
  Platform/IconExtractor.cs               PrivateExtractIconsW → 48×48 PNG bytes (hand-written PNG encoder)
  Install/TempWorkspace.cs                base moves to ProgramData; isElevated injectable
  Install/InstallMarker.cs                Write/Remove/ReadAll over registry
  Install/UninstallService.cs, Install/CommandLineSplitter.cs
  Install/MsiNative.cs                    + MsiConfigureProductExW
  Install/InstallService.cs               uses repo key fns, ErrorText, marker
  Repository/IRepositorySource.cs         + GetPackageKeyAsync / GetDocsKeyAsync
  Model/Catalog.cs                        + Bundle, BundleItem, UninstallSpec, new trailing params
  Model/BundleResolver.cs
  Scanning/PeripheralCategorizer.cs, Scanning/ScanHistory.cs
  Versioning/InstalledAppsScanner.cs      + uninstall/icon fields, FindForPackage
  Vault/PackageBuilder.cs, VaultAdmin.cs, VaultStore.cs
  Logging/LogEntry.cs                     + ScanReportJson
src/Installer.App/
  ViewModels/ScanReportViewModel.cs       overview, groups, search, read-only mode
  ViewModels/PackageListViewModel.cs, PackageRowViewModel.cs   icons, selection, bundles, uninstall
  ViewModels/QueueInstallViewModel.cs     (replaces InstallViewModel)
  ViewModels/AdminViewModel.cs            + bundles tab, scan-history tab, async log load
  ViewModels/MainViewModel.cs             + VaultInfo, ReadOnlyNotice
  Converters/IconConverter.cs             byte[]/base64 → BitmapImage
  Views/*.xaml                            redesigned
  App.xaml.cs                             crash log file
src/Installer.Packager/Program.cs         + add-bundle, remove-bundle; icon extractor wiring
build/build-portable.ps1, docs/e2e-checklist.md, samples/7zip/README.md
```

---

### Task 1: Protected workspace in ProgramData + leaner publish

**Files:**
- Create: `src/Installer.Core/Platform/SecureDirectory.cs` and `src/Installer.Core/Errors/Exceptions.cs`
- Modify: `src/Installer.Core/Install/TempWorkspace.cs` and `build/build-portable.ps1`
- Test: `tests/Installer.Core.Tests/Install/TempWorkspaceTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class WorkspaceUnsafeException : Exception` and `public sealed class UnsafePathException : Exception`, both in namespace `Installer.Core.Errors`, both with a `(string message)` ctor.
  - `public static class SecureDirectory`:
    - `static void CreateProtected(string path, bool elevated)`. When elevated, it applies a protected DACL (Administrators and SYSTEM, FullControl, CI|OI) and sets the owner to BUILTIN\Administrators. When not elevated, it also grants the current user FullControl (dev and test runs). It throws `WorkspaceUnsafeException(Strings.WorkspaceUnsafe)` if `path` exists as a reparse point, or if any existing ancestor between `%ProgramData%` and `path` is a reparse point.
    - `static bool IsElevated()`, which uses WindowsPrincipal with the Administrator role.
  - `TempWorkspace.Create(string? baseDir = null, Func<bool>? isElevated = null)`. The base defaults to `%ProgramData%\SecureInstaller\work`. The base is (re)secured through `SecureDirectory.CreateProtected` on every call, then the child `<guid N>` is created with the same ACL in one call.
  - `TempWorkspace.SweepStale(TimeSpan olderThan, string? baseDir = null)` sweeps the new base **and** the legacy `%TEMP%` `SI_<32hex>` folders.

- [ ] **Step 1: Write failing tests**
```csharp
[Fact] void Workspace_is_created_under_given_base()                  // base = temp test dir; ws.Path starts with base + "\\"
[Fact] void Elevated_branch_acl_has_admins_and_system_only_and_owner_admins() // isElevated: () => true; rules SetEquals {BA, SY}; owner == BA (where SetOwner fails non-elevated, assert the DirectorySecurity built by an internal BuildSecurity(true) instead)
[Fact] void Non_elevated_branch_includes_current_user()
[Fact] void Base_that_is_a_junction_throws_WorkspaceUnsafe()        // mklink /J base → elsewhere
[Fact] void SweepStale_cleans_new_base_and_legacy_temp()
```
- [ ] **Step 2:** Run `dotnet test --filter TempWorkspaceTests`. Expect FAIL.
- [ ] **Step 3:** Implement. Expose `internal static DirectorySecurity BuildSecurity(bool elevated)` so the elevated ACL is testable without elevation. Remove the old `%TEMP%` base from `Create`.
- [ ] **Step 4:** In `build/build-portable.ps1`, change the publish flags to exactly the Global Constraints value. After publishing, compute the total size of `<Out>\SecureInstaller` and print `Dung lượng: {MB} MB`. Fail with a clear message if it is over 120.
- [ ] **Step 5:** Run `dotnet test`, then run the script with `-Out <scratchpad>\usb -InitVault -WithDemo -AdminPassword "Test@12345"`. Expect all tests to pass and the printed size to be ≤ 120 MB. Do not launch the exe. Delete the scratch output afterwards.
- [ ] **Step 6:** Commit with the message `feat(core): protected ProgramData workspace; compressed publish without native self-extract`.

---

### Task 2: Junction-ancestor checks + hardened fallback log dir

**Files:**
- Create: `src/Installer.Core/Platform/SafePath.cs`
- Modify: `Install/PostActionRunner.cs`, `Install/ZipInstaller.cs`, `Logging/EncryptedLog.cs`
- Test: `tests/Installer.Core.Tests/Platform/SafePathTests.cs`, plus additions to `PostActionRunnerTests` and `ZipInstallerTests`

**Interfaces:**
- Consumes: `UnsafePathException` and `SecureDirectory.CreateProtected` from Task 1.
- Produces: `public static class SafePath { static void EnsureNoReparseAncestors(string fullPath); }`. It walks from the drive root down to `fullPath`. For each component that **exists**, it throws `UnsafePathException(Strings.UnsafePath)` when that component has `FileAttributes.ReparsePoint`. Components that do not exist are skipped. A UNC or `\\?\` input throws.
- PostActionRunner (copy and delete) and ZipInstaller (TargetDir) call it after expansion and before any IO. Any `UnsafePathException` maps to result error `Strings.UnsafePath`; ZipInstaller returns Failed with that message.
- `EncryptedLog` creates the default fallback dir through `SecureDirectory.CreateProtected(dir, SecureDirectory.IsElevated())`. On `WorkspaceUnsafeException` it treats the fallback as unavailable: Append swallows, as it already does.

- [ ] **Step 1: Write failing tests**
```csharp
[Fact] void Junction_parent_is_rejected()                 // tmp\real, tmp\link → junction to real; EnsureNoReparseAncestors(tmp\link\a\b) throws
[Fact] void Missing_tail_components_are_allowed()          // tmp\x\y\z where only tmp exists → no throw
[Fact] void Plain_path_passes()
[Fact] void Delete_under_junction_parent_is_refused_and_target_survives()   // PostActionRunner; file inside real dir still exists
[Fact] void Zip_target_under_junction_fails_with_UnsafePath()
```
- [ ] **Step 2:** Run `dotnet test --filter "SafePathTests|PostActionRunnerTests|ZipInstallerTests"`. Expect FAIL.
- [ ] **Step 3:** Implement and wire.
- [ ] **Step 4:** Run the same filter, then the full suite. Expect PASS.
- [ ] **Step 5:** Commit with the message `feat(core): refuse reparse-point ancestors for post-actions, zip target and fallback logs`.

---

### Task 3: Key seam via the repository, separate docs key, catalog format 2

**Files:**
- Modify: `Repository/IRepositorySource.cs`, `Repository/PortableRepositorySource.cs`, `Install/InstallService.cs`, `Model/Catalog.cs`, `Vault/PackageBuilder.cs`, and `src/Installer.App/AppServices.cs` (scan log through the repo)
- Test: `tests/Installer.Core.Tests/Install/InstallServiceTests.cs` and `tests/Installer.Core.Tests/Vault/FormatCompatTests.cs`

**Interfaces:**
- Produces:
  - `IRepositorySource` adds `Task<byte[]> GetPackageKeyAsync(PackageEntry pkg, CancellationToken ct)` and `Task<byte[]> GetDocsKeyAsync(PackageEntry pkg, CancellationToken ct)`.
  - Portable implementation: `Convert.FromBase64String(pkg.KeyB64)` and `pkg.DocsKeyB64 ?? pkg.KeyB64`. A `FormatException` becomes `PackageCorruptException`.
  - `PackageEntry` gets these trailing parameters: `long BlobSize = 0, string? DocsKeyB64 = null, string? IconPngB64 = null, UninstallSpec? Uninstall = null`.
  - `record UninstallSpec(string Type, string? Command = null, string? Args = null)`. Type is `"msi" | "command" | "zip"`.
  - `Catalog` gets the trailing parameters `List<Bundle>? Bundles = null, int Format = 1`.
  - `record Bundle(string Id, string Name, string Description, List<BundleItem> Items)` and `record BundleItem(string PackageId, string? Version = null)`.
  - PackageBuilder writes `BlobSize` = length of the .enc file, generates a separate random `DocsKeyB64` for docs, and every catalog write sets `Format = 2`.
  - InstallService no longer reads `pkg.KeyB64`. It uses only `repo.GetPackageKeyAsync` and `GetDocsKeyAsync`.
  - AppServices writes the scan log through the `IRepositorySource` instance (PortableRepositorySource), not through `EncryptedLog` directly.
- Manifest: optional `"uninstall": {"type": "...", "command": "...", "args": "..."}` is parsed into `Uninstall`. Validation: type must be one of the three; `command` is required when type is `command`.

- [ ] **Step 1: Write failing tests**
```csharp
[Fact] void Format1_catalog_json_without_new_fields_deserializes_with_defaults()   // literal Plan-1 JSON → BlobSize 0, DocsKeyB64 null, Bundles null, Format 1
[Fact] void New_package_has_separate_docs_key_and_blob_size()
[Fact] void InstallService_uses_repository_key_not_catalog()     // fake repo returns key; pkg.KeyB64 = "garbage" → install still succeeds
[Fact] void Legacy_docs_without_docs_key_still_open()            // DocsKeyB64 null → docs decrypt with package key
[Fact] void Manifest_uninstall_command_requires_command()
```
- [ ] **Step 2:** Run `dotnet test --filter "InstallServiceTests|FormatCompatTests|VaultAdminTests"`. Expect FAIL.
- [ ] **Step 3:** Implement. Update every existing `IRepositorySource` fake.
- [ ] **Step 4:** Run the full suite. Expect PASS.
- [ ] **Step 5:** Commit with the message `feat(core): repository key retrieval, separate docs key, catalog format 2`.

---

### Task 4: User-facing Vietnamese errors + Release crash log

**Files:**
- Create: `src/Installer.Core/Errors/ErrorText.cs`
- Modify: `Strings.cs`, `Install/InstallService.cs`, `Install/ZipInstaller.cs`, `Install/MsiInstaller.cs`, `Install/ExeInstaller.cs`, `src/Installer.App/ViewModels/{LoginViewModel,AdminViewModel,PackageListViewModel}.cs`, `src/Installer.App/App.xaml.cs`
- Test: `tests/Installer.Core.Tests/Errors/ErrorTextTests.cs`

**Interfaces:**
- Produces: `public static class ErrorText { static string ForUser(Exception ex); }`. Rules are checked in order:

| Exception | Returned text |
|---|---|
| UnsafePathException, WorkspaceUnsafeException, InvalidDataException, NotAdminException, BadCredentialsException, AccountLockedException | `ex.Message` (we author these messages) |
| PackageCorruptException | `Strings.PackageCorrupt` |
| VaultTamperedException, CryptographicException | `Strings.VaultTampered` |
| UnauthorizedAccessException | `Strings.AccessDenied` |
| IOException (including subclasses) | `Strings.IoError` |
| OperationCanceledException | `"Người dùng hủy cài đặt"` |
| InvalidOperationException whose message contains at least one non-ASCII character (ours are Vietnamese) | `ex.Message` |
| anything else | `Strings.Unexpected` |

- Every place that previously put `ex.Message` into a user-visible outcome, Error or Status now calls `ErrorText.ForUser`. The raw `ex.ToString()` goes only to the log `Detail` or the crash log.
- `App.xaml.cs` handlers (Dispatcher, AppDomain, TaskScheduler) append `"{ISO ts} {ex}"` to `%LOCALAPPDATA%\SecureInstaller\crash.log`, best effort, then show `ErrorText.ForUser(ex)` in the existing MessageBox format.

- [ ] **Step 1: Write failing tests.** Add one `[Theory]` row per mapping row in the table. Also add `[Fact] void Install_io_failure_shows_IoError_and_no_path()`: a fake repo throws `IOException("D:\\secret\\vault\\x")`, and the test asserts `outcome.Message == Strings.IoError` and that the logged `Detail` contains the path.
- [ ] **Step 2:** Run `dotnet test --filter "ErrorTextTests|InstallServiceTests"`. Expect FAIL.
- [ ] **Step 3:** Implement and apply everywhere listed above.
- [ ] **Step 4:** Run the full suite. Fix any App tests that asserted raw messages.
- [ ] **Step 5:** Commit with the message `feat: map exceptions to Vietnamese user messages; Release crash log`.

---

### Task 5: Blob integrity at open + vault info / read-only notice

**Files:**
- Modify: `Vault/VaultStore.cs`, `src/Installer.App/ViewModels/MainViewModel.cs`, `Views/MainWindow.xaml`, `AppServices.cs`
- Test: `tests/Installer.Core.Tests/Vault/VaultStoreTests.cs` and `tests/Installer.App.Tests/MainViewModelTests.cs`

**Interfaces:**
- `VaultStore.Unlock`: after the catalog verifies, for each package, if `vault\packages\<BlobFile>` is missing, or if `BlobSize > 0` and the file length differs, it throws `VaultTamperedException(Strings.VaultTampered)`.
- `MainViewModel` adds `string? VaultInfo` (= `string.Format(Strings.VaultInfo, catalog.Version, catalog.UpdatedAt.ToLocalTime())`) and `string? ReadOnlyNotice` (= `Strings.ReadOnlyNotice` when `store.IsReadOnly`). AppServices sets both after login. MainWindow shows them in a slim header bar above `Current` on every screen after login.

- [ ] **Step 1: Write failing tests**
```csharp
[Fact] void Replaced_blob_with_different_size_throws_VaultTampered_on_unlock()
[Fact] void Missing_blob_throws_VaultTampered_on_unlock()
[Fact] void Legacy_entry_with_BlobSize_0_skips_size_check()
[Fact] void VaultInfo_and_ReadOnlyNotice_text()      // App test: "Kho phiên bản 7 · cập nhật 11/11/2026"
```
- [ ] **Step 2:** Run the RED check. Expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Make the tests pass, then run the full suite.
- [ ] **Step 5:** Commit with the message `feat: detect replaced blobs at open; show vault version/date and read-only notice`.

---

### Task 6: Install marker + richer installed-app data

**Files:**
- Create: `Platform/IRegistryWriter.cs`, `Platform/RegistryWriter.cs`, `Install/InstallMarker.cs`
- Modify: `Versioning/InstalledAppsScanner.cs`, `Install/InstallService.cs`
- Test: `tests/Installer.Core.Tests/Install/InstallMarkerTests.cs`, `InstalledAppsScannerTests.cs`, and `tests/Installer.Core.Tests/Fakes/FakeRegistry.cs` (implement the writer too)

**Interfaces:**
- Produces:
  - `interface IRegistryWriter { void SetString(RegistryHive hive, RegistryView view, string path, string name, string value); void DeleteKey(RegistryHive hive, RegistryView view, string path); }`. The real implementation uses `CreateSubKey`/`DeleteSubKeyTree(throwOnMissing:false)`.
  - `sealed class InstallMarker(IRegistryReader reg, IRegistryWriter writer)`:
    - `void Write(string packageId, string version, DateTimeOffset at)` writes to path `SOFTWARE\SecureInstaller\Installed\<id>`, HKLM, Registry64.
    - `void Remove(string packageId)`.
    - `IReadOnlyDictionary<string,string> ReadAll()` returns id → version.
  - `InstalledApp` gets these trailing parameters: `string? UninstallString = null, string? QuietUninstallString = null, string? DisplayIcon = null, bool IsMarker = false`. They are filled from the Uninstall key values of the same names, as strings only.
  - `InstalledAppsScanner(IRegistryReader reg, InstallMarker? marker = null)` adds `IReadOnlyList<InstalledApp> FindForPackage(PackageEntry pkg)`. This returns `Find(pkg.Detect)`, plus, if the marker holds `pkg.Id`, `new InstalledApp(pkg.Name, markerVersion, "marker:" + pkg.Id, true, false, IsMarker: true)`.
  - `InstallService` takes an optional `InstallMarker? marker` ctor parameter. When the outcome is Success or RebootRequired, it calls `marker.Write(pkg.Id, pkg.Version, now)`, best effort, with failures added to Detail.

- [ ] **Step 1: Write failing tests**
```csharp
[Fact] void Marker_roundtrip_write_read_remove()
[Fact] void FindForPackage_includes_marker_entry()
[Fact] void Uninstall_fields_are_read_as_strings_and_dword_ignored()
[Fact] void Successful_install_writes_marker_failed_does_not()
```
- [ ] **Step 2:** Run `dotnet test --filter "InstallMarkerTests|InstalledAppsScannerTests|InstallServiceTests"`. Expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Make the tests pass, then run the full suite.
- [ ] **Step 5:** Commit with the message `feat(core): HKLM install marker and uninstall/icon fields for installed apps`.

---

### Task 7: UninstallService

**Files:**
- Create: `Install/UninstallService.cs`, `Install/CommandLineSplitter.cs`
- Modify: `Install/MsiNative.cs`, `Install/MsiInstaller.cs` (extract a shared `RunMsiAsync(Func<uint> call, …)`)
- Test: `tests/Installer.Core.Tests/Install/UninstallServiceTests.cs`, `CommandLineSplitterTests.cs`

**Interfaces:**
- Consumes:
  - `InstallMarker`, `InstalledApp` (Task 6)
  - `SafePath` / PostActionRunner delete (Task 2)
  - `ExeInstaller`, `ExitCodeMapper`
  - `IRepositorySource.WriteLog`
- Produces:
  - `static class CommandLineSplitter { static (string Exe, string Args) Split(string commandLine); }`. If the line starts with `"`, the exe is the text up to the next `"`. Otherwise it is the text up to and including the first `.exe` (case-insensitive). The rest, trimmed, is the args. It throws `InvalidDataException` when there is no exe.
  - `sealed class UninstallService(IRepositorySource repo, InstallMarker marker, Func<InstallerType, IInstallerRunner> exeRunner)` with:
    - `bool CanUninstall(PackageEntry pkg, IReadOnlyList<InstalledApp> installed)`
    - `Task<InstallOutcome> UninstallAsync(PackageEntry pkg, IReadOnlyList<InstalledApp> installed, string username, HardwareInfo hw, IProgress<InstallProgress> progress, CancellationToken ct)`
  - Strategy: pick the first one that applies.
    1. `pkg.Uninstall?.Type == "zip"` or `pkg.InstallerType == Zip` → delete `pkg.TargetDir` through `PostActionRunner.Run([new PostAction("delete", null, targetDir)], "")`. Ok → Success.
    2. `pkg.Uninstall?.Type == "msi"`, or `pkg.InstallerType == Msi`, with a ProductCode taken from `pkg.Detect.ProductCode`, or else from an installed match that is `!PerUser` and whose `KeyName` is a GUID → `MsiConfigureProductExW(code, 0, 2 /*INSTALLSTATE_ABSENT*/, "REBOOT=ReallySuppress")`, using the same silent UI, progress and cancel machinery as MsiInstaller.
    3. `pkg.Uninstall?.Type == "command"` → expand env vars in `Command`. It must be fully qualified, pass `SafePath`, and must not start with `\\`. Run ExeInstaller with `Args`.
    4. Otherwise, the first installed match with `!PerUser` and a non-empty `QuietUninstallString` → `CommandLineSplitter.Split`, then ExeInstaller. **Matches with `PerUser == true` are never used.**
    5. Otherwise, `CanUninstall` is false.
  - On Success or RebootRequired, call `marker.Remove(pkg.Id)`.
  - Log with Action `"uninstall"`. Use the same Detail rules as install (Task 4 ErrorText for Message).
  - Timeout = `pkg.TimeoutSec`.

- [ ] **Step 1: Write failing tests**
```csharp
[Theory] [InlineData("\"C:\\P F\\u.exe\" /S", "C:\\P F\\u.exe", "/S")] [InlineData("C:\\Tools\\un.exe -q", "C:\\Tools\\un.exe", "-q")] void Split_cases(...)
[Fact] void Zip_uninstall_deletes_target_and_marker()
[Fact] void Command_from_hkcu_only_is_never_used()          // only PerUser match has QuietUninstallString → CanUninstall false
[Fact] void Hklm_quiet_uninstall_string_runs_through_runner() // FakeRunner records path/args
[Fact] void Manifest_command_must_be_fully_qualified()
[Fact] void Uninstall_logs_action_uninstall()
```
- [ ] **Step 2:** Run `dotnet test --filter "UninstallServiceTests|CommandLineSplitterTests"`. Expect FAIL.
- [ ] **Step 3:** Implement. The MSI path is verified in E2E only.
- [ ] **Step 4:** Make the tests pass, then run the full suite.
- [ ] **Step 5:** Commit with the message `feat(core): uninstall service (zip, msi, manifest command, HKLM quiet string)`.

---

### Task 8: Package icons

**Files:**
- Create: `Platform/IconExtractor.cs`
- Modify: `Vault/PackageBuilder.cs`, `Vault/VaultAdmin.cs` (pass the extractor), `src/Installer.Packager/Program.cs`, `src/Installer.App/AppServices.cs`
- Test: `tests/Installer.Core.Tests/Platform/IconExtractorTests.cs` and `VaultAdminTests`

**Interfaces:**
- Produces:
  - `public static class IconExtractor`:
    - `static byte[]? ExtractPng(string filePath, int index = 0, int size = 48)`. Uses `PrivateExtractIconsW`, then `GetIconInfo` + `GetDIBits` into a 32-bpp BGRA buffer, then `DestroyIcon`/`DeleteObject`, then the PNG encoder. Returns null on any failure.
    - `static byte[] EncodePng(int w, int h, byte[] rgba)`. Writes the signature, IHDR (8-bit RGBA), and IDAT via `ZLibStream` with filter byte 0 per row, then IEND. CRC32 is a small table implementation.
    - `static (string Path, int Index) ParseDisplayIcon(string value)`: optional quotes, optional trailing `,index`.
  - `VaultAdmin(VaultSession session, Func<string, byte[]?>? iconFromExe = null)`.
  - `PackageBuilder.Build` decides the icon in this order:
    1. `icon.png` in the source folder. It must start with the PNG signature and be ≤ 24 KB, else InvalidDataException `"icon.png phải là ảnh PNG ≤ 24 KB"`.
    2. Otherwise, for an `exe` installer, `iconFromExe(installerPath)`, but only if the result is ≤ 24 KB.
    3. Otherwise null.

    The result is stored in `IconPngB64`.
  - App and Packager pass `p => IconExtractor.ExtractPng(p)`.
  - `PackageRowViewModel` gets the installed-app icon from `IconExtractor.ExtractPng(path, index)` for the first `!PerUser` match with a `DisplayIcon` (cache per path).

- [ ] **Step 1: Write failing tests**
```csharp
[Fact] void EncodePng_produces_valid_signature_and_chunks()  // starts 89 50 4E 47; contains "IHDR","IDAT","IEND"
[Fact] void Extract_from_notepad_returns_png()                // %SystemRoot%\System32\notepad.exe (real file; read-only)
[Fact] void Extract_from_missing_file_returns_null()
[Theory] [InlineData("\"C:\\a b\\x.exe\",3","C:\\a b\\x.exe",3)] [InlineData("C:\\x.ico","C:\\x.ico",0)] void ParseDisplayIcon_cases(...)
[Fact] void Icon_png_in_folder_is_used_and_oversize_rejected()
```
- [ ] **Step 2:** Run `dotnet test --filter "IconExtractorTests|VaultAdminTests"`. Expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Make the tests pass, then run the full suite.
- [ ] **Step 5:** Commit with the message `feat: package icons from icon.png or exe; installed-app icons from HKLM DisplayIcon`.

---

### Task 9: Peripheral categories + persisted scan history

**Files:**
- Create: `Scanning/PeripheralCategorizer.cs`, `Scanning/ScanHistory.cs`
- Modify: `Scanning/HardwareScanner.cs` (add the `USBSTOR\` prefix and the `MEDIA` class), `Logging/LogEntry.cs`, `src/Installer.App/AppServices.cs` (scan log carries the JSON)
- Test: `tests/Installer.Core.Tests/Scanning/PeripheralCategorizerTests.cs`, `ScanHistoryTests.cs`

**Interfaces:**
- Produces:
  - `enum DeviceCategory { KeyboardMouse, UsbStorage, Printer, Camera, Bluetooth, Audio, Other }`.
  - `static class PeripheralCategorizer { static DeviceCategory Categorize(DeviceInfo d); static string Label(DeviceCategory c); }`. Labels are verbatim from Global Constraints. Rules, checked in order (prefix tests are OrdinalIgnoreCase):

    | Condition | Category |
    |---|---|
    | PnpClass Keyboard or Mouse, or id starts `HID\` | KeyboardMouse |
    | id starts `USBSTOR\` or PnpClass DiskDrive or WPD | UsbStorage |
    | PnpClass Printer or PrintQueue, or id starts `SWD\PRINTENUM\` | Printer |
    | PnpClass Camera or Image | Camera |
    | PnpClass Bluetooth or id starts `BTHENUM\` | Bluetooth |
    | PnpClass MEDIA or AudioEndpoint | Audio |
    | anything else | Other |

  - `LogEntry` gets the trailing parameter `string? ScanReportJson = null`. The scan log sets it to `JsonSerializer.Serialize(report, Json.Options)`.
  - `record ScanHistoryItem(DateTimeOffset Ts, string Username, string Hostname, string? BiosSerial, ScanReport Report)`.
  - `static class ScanHistory { static List<ScanHistoryItem> From(IEnumerable<LogEntry> entries); }`. Keeps Action `"scan"` entries with non-null JSON that deserializes; skips the rest. Sorted by Ts descending.

- [ ] **Step 1: Write failing tests:** a `[Theory]` per categorizer rule, plus `ScanHistory_roundtrips_report_and_skips_bad_json` and `Old_log_entry_without_json_deserializes`.
- [ ] **Step 2:** Run `dotnet test --filter "PeripheralCategorizerTests|ScanHistoryTests|HardwareScannerTests"`. Expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Make the tests pass, then run the full suite.
- [ ] **Step 5:** Commit with the message `feat(core): peripheral categories and persisted scan history`.

---

### Task 10: Scan report redesign + re-view

**Files:**
- Modify: `src/Installer.App/ViewModels/ScanReportViewModel.cs`, `Views/ScanReportView.xaml`, `Themes/Theme.xaml`, `AppServices.cs`
- Test: `tests/Installer.App.Tests/ScanReportViewModelTests.cs`

**Interfaces:**
- Consumes: `PeripheralCategorizer` and `ScanHistoryItem` (Task 9).
- Produces:
  - `record OverviewItem(string Label, string Value, bool IsWarning)`. Items, in order:
    - `"Windows"` → verdict text, warning when CrackSuspected or Suspicious
    - `"Office"` → the same rule
    - `"Internet"` → `"Có"`/`"Không"`
    - `"File từ khóa"` → count, warning when > 0
    - `"Thiết bị"` → peripheral count
  - `partial class PeripheralGroup : ObservableObject { string Label; int Count; ObservableCollection<DeviceInfo> Items; [ObservableProperty] bool isExpanded /* default false */; }`. `PeripheralGroups` are sorted by category enum order and omit empty groups.
  - `[ObservableProperty] string deviceSearch`. Filtering keeps devices whose Name or DeviceId contains the text (OrdinalIgnoreCase), recomputes Count, and **expands** groups with matches when the search is non-empty.
  - `static ScanReportViewModel ForReport(ScanReport report, string title, Action onBack)` creates a read-only instance: no scan runs, the Continue button reads `"Quay lại"` and calls onBack. `Title` is `"Báo cáo quét"` normally, or the given title, e.g. `"Lịch sử quét — PC-01 — 10/11/2026 14:30"`.
- The view follows the spec layout: an overview strip of cards on top, then tabs in the order `Máy tính | Thiết bị ngoại vi | Mạng | Bản quyền | File từ khóa`. Load the `frontend-design` skill first.
- The view must stay usable at 1024×640 with no horizontal scroll. Long lists virtualize.

- [ ] **Step 1: Write failing tests**
```csharp
[Fact] void Overview_has_five_items_with_warnings()
[Fact] void Peripherals_grouped_collapsed_by_default_with_counts()
[Fact] void Device_search_filters_and_expands_matching_groups()
[Fact] void ForReport_is_read_only_and_back_calls_onBack()
```
- [ ] **Step 2:** Run `dotnet test tests/Installer.App.Tests`. Expect FAIL.
- [ ] **Step 3:** Implement the VM, then the view.
- [ ] **Step 4:** Make the tests pass. `dotnet build src/Installer.App` must give 0 warnings.
- [ ] **Step 5:** Commit with the message `feat(app): redesigned scan report with overview, grouped peripherals and read-only re-view`.

---

### Task 11: Package list redesign: icons, multi-select queue, uninstall, x86/x64

**Files:**
- Create: `ViewModels/QueueInstallViewModel.cs`, `Converters/IconConverter.cs`
- Delete: `ViewModels/InstallViewModel.cs`, `Views/InstallView.xaml(.cs)`, replaced by `Views/QueueInstallView.xaml`
- Modify: `ViewModels/PackageListViewModel.cs`, `PackageRowViewModel.cs`, `Views/PackageListView.xaml`, `MainViewModel.cs` (CloseBlockedMessage now checks QueueInstallViewModel), `AppServices.cs`
- Test: `tests/Installer.App.Tests/PackageListViewModelTests.cs` and `QueueInstallViewModelTests.cs` (replacing InstallViewModelTests)

**Interfaces:**
- Consumes:
  - `FindForPackage` (Task 6)
  - `UninstallService.CanUninstall/UninstallAsync` (Task 7)
  - `IconPngB64` (Task 8)
  - `ScanReportViewModel.ForReport` (Task 10)
- Produces:
  - `record QueueItem(PackageEntry Package)` with observable `Status` (the verbatim queue texts) and `Message`.
  - `QueueInstallViewModel(string title, IReadOnlyList<PackageEntry> items, Func<PackageEntry, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> run, Action onBack, string runningText = "Đang cài")`. It also has an internal overload that takes a progress factory, as before.
    - Properties: `Items`, `Header` (`"Gói {i}/{n}"`), `Percent`, `IsIndeterminate`, `Step`, `IsDone`, `CancelCommand`, `BackCommand`, `Completion`.
    - Runs items sequentially. Outcome → status:
      - Success → `"Thành công"`
      - RebootRequired → `"Cần khởi động lại"`
      - Failed or Timeout → `"Lỗi"`, with `Message = outcome.Message`
      - the cancelled item → `"Đã hủy"`
      - items after a cancel → `"Đã bỏ qua"`
      - a failed item does **not** stop the queue
    - If any item ended in RebootRequired, the done text adds `"Hãy khởi động lại máy để hoàn tất."`.
  - `PackageRowViewModel` adds:
    - `[ObservableProperty] bool isSelected` (setter ignored when !Allowed)
    - `byte[]? Icon` and `byte[]? InstalledIcon`
    - `string InstalledVersion`, which lists every comparable match, e.g. `"23.01 (x64), 22.01 (x86)"`
    - `bool CanUninstall` and `UninstallCommand`
  - `PackageListViewModel` ctor changes:
    - `findInstalled` becomes `Func<PackageEntry, IReadOnlyList<InstalledApp>>`.
    - adds `uninstall: Func<PackageEntry, IReadOnlyList<InstalledApp>, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>>`
    - adds `canUninstall: Func<PackageEntry, IReadOnlyList<InstalledApp>, bool>`
    - adds `viewScan: Action`
  - `PackageListViewModel` adds:
    - `SelectedCount`, `InstallSelectedLabel` (`"Cài các mục đã chọn ({n})"`), `InstallSelectedCommand` (disabled when 0)
    - `ViewScanCommand`
    - the per-row Install button, which becomes a queue of 1
  - Downgrade confirms are **collected once**: before starting, for every selected row with NeedsDowngradeConfirm, one confirm text lists all of them. Rows the user declines are dropped.
  - Selection order: if a bundle was applied (Task 13), bundle order; otherwise display order.
  - After the queue's Back, all rows refresh and the selection clears.
  - Uninstall uses QueueInstallViewModel with title `"Gỡ cài đặt"`, `runningText = "Đang gỡ"`, after `confirm($"Gỡ {name} {version} khỏi máy?")`. Rows with `!CanUninstall` show a tooltip `Strings.NoUninstall`.
  - `ViewScanCommand` navigates to `ScanReportViewModel.ForReport(scan, "Báo cáo quét", () => navigate(this))`. Selection is preserved.
- View: an icon column (48 px, default icon when null), a checkbox column, and actions (Hướng dẫn, Gỡ). The top toolbar holds "Xem lại báo cáo quét", the bundle picker placeholder (filled in Task 13) and the primary install button. Load `frontend-design` first.

- [ ] **Step 1: Write failing tests**
```csharp
[Fact] void Blocked_row_cannot_be_selected()
[Fact] void Install_selected_runs_in_order_and_reports_each_status()
[Fact] void Failed_item_does_not_stop_queue()
[Fact] void Cancel_marks_current_cancelled_and_rest_skipped()
[Fact] void Downgrade_confirms_are_asked_once_and_declined_rows_dropped()
[Fact] void Installed_version_lists_x64_and_x86()
[Fact] void Uninstall_hidden_when_cannot_and_runs_queue_when_can()
[Fact] void View_scan_and_back_keeps_selection()
[Fact] void Close_blocked_while_queue_running()
```
- [ ] **Step 2:** Run `dotnet test tests/Installer.App.Tests`. Expect FAIL.
- [ ] **Step 3:** Implement the VMs, the IconConverter (base64 or byte[] → frozen BitmapImage; null → the default icon resource) and the views. Wire AppServices: real `FindForPackage`, `UninstallService` with the real ExeInstaller factory, and the marker over the real registry.
- [ ] **Step 4:** Make the tests pass. The build must give 0 warnings.
- [ ] **Step 5:** Commit with the message `feat(app): package icons, multi-select install queue, uninstall, x86/x64 versions`.

---

### Task 12: Bundles in Core + CLI

**Files:**
- Create: `Model/BundleResolver.cs`
- Modify: `Vault/VaultAdmin.cs`, `src/Installer.Packager/Program.cs`, `Args.cs`
- Test: `tests/Installer.Core.Tests/Vault/BundleTests.cs` and `Packager/ArgsTests.cs`

**Interfaces:**
- Produces:
  - `static class BundleResolver { static List<(BundleItem Item, PackageEntry? Package)> Resolve(Catalog c, Bundle b); }`. Matching is by id, OrdinalIgnoreCase. If Version is given, the exact version is used; if Version is null, the highest version via `VersionComparer.Compare` is used. Order follows `b.Items`. A missing package gives null.
  - `VaultAdmin` adds:
    - `Bundle AddBundle(Bundle b)`, `Bundle UpdateBundle(Bundle b)` (match by Id) and `void RemoveBundle(string id)`.
    - Validation: Id matches `^[A-Za-z0-9._-]+$`; Name is non-blank; Items are non-empty; every referenced id/version must resolve, else InvalidDataException `"Bộ gói tham chiếu gói không có trong kho: {id}"`.
    - A duplicate Id on Add, or a missing Id on Update or Remove, throws InvalidOperationException `"Không tìm thấy bộ gói"` or `"Bộ gói đã tồn tại"` respectively.
    - Each change goes through the existing commit path (Version++).
  - Packager:
    - `add-bundle <root> <bundle.json> --user <u> [--password]`. The bundle.json uses snake_case Bundle JSON. It creates the bundle or updates it if it exists.
    - `remove-bundle <root> <id> --user <u>`.
    - Stdout: `Đã lưu bộ gói {name}` / `Đã xóa bộ gói {id}`.
  - RemovePackage does **not** cascade into bundles; stale references are handled in the UI.

- [ ] **Step 1: Write failing tests:** `Resolve_latest_and_exact_version`, `Resolve_missing_returns_null_entry`, `AddBundle_rejects_unknown_package`, `Update_and_remove_bundle`, `Bundle_survives_reopen`, `Cli_add_bundle_returns_0`.
- [ ] **Step 2:** Run `dotnet test --filter "BundleTests|ArgsTests"`. Expect FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Make the tests pass, then run the full suite.
- [ ] **Step 5:** Commit with the message `feat: role bundles in catalog with admin API and CLI`.

---

### Task 13: Bundle UI + admin scan history + admin log polish

**Files:**
- Modify: `ViewModels/PackageListViewModel.cs`, `ViewModels/AdminViewModel.cs`, `Views/PackageListView.xaml`, `Views/AdminView.xaml`, `AppServices.cs`
- Test: `tests/Installer.App.Tests/PackageListViewModelTests.cs` and `AdminViewModelTests.cs`

**Interfaces:**
- Consumes:
  - `BundleResolver`, `VaultAdmin` bundle API (Task 12)
  - `ScanHistory` (Task 9)
  - `ScanReportViewModel.ForReport` (Task 10)
- Produces:
  - `PackageListViewModel` adds:
    - `Bundles`, the bundle list (hidden when empty)
    - `[ObservableProperty] Bundle? selectedBundle`
    - `ApplyBundleCommand`: clears the selection, then selects resolvable and Allowed rows in bundle order. `BundleNotices` (strings) lists `"{name}: {reason}"` for blocked rows and `"{id}: Không có trong kho"` for missing ones.
  - `AdminViewModel` adds a **Bộ gói** tab:
    - a list, plus an editor with `EditId`, `EditName`, `EditDescription` and `EditItems`. EditItems takes one line per item, `id` or `id@version`.
    - `SaveBundleCommand` (add or update) and `RemoveBundleCommand` (with confirm), all running through the existing async Run helper.
  - `AdminViewModel` adds a **Lịch sử quét** tab:
    - `ScanHistory.From(logs)`, filtered by `MachineFilter`, FromDate and ToDate.
    - Paged 200 per page with `PageText` `"Trang {p}/{n}"` and `NextPage`/`PrevPage`.
    - `OpenScanCommand(item)` navigates to `ScanReportViewModel.ForReport(item.Report, $"Lịch sử quét — {item.Hostname} — {item.Ts.ToLocalTime():dd/MM/yyyy HH:mm}", back to admin)`. AdminViewModel gets a `navigate` delegate for this.
  - Log loading moves into `Task.Run` (`LoadLogsAsync`, also used by the history tab), and a successful load clears `Error`. Fixes the backlog items.
  - Cancel feedback: QueueInstallViewModel's Cancel sets `Step = "Đang hủy…"` immediately.
  - Rewrite `Busy_disables_commands_during_operation`. Gate the operation with a TaskCompletionSource-based picker and assert **outside** the PropertyChanged handler while the operation is pending.

- [ ] **Step 1: Write failing tests**
```csharp
[Fact] void Apply_bundle_selects_in_bundle_order_and_lists_blocked_and_missing()
[Fact] void Admin_save_bundle_parses_lines_and_persists()
[Fact] void Admin_invalid_bundle_line_shows_error()
[Fact] void Scan_history_lists_filters_pages_and_opens_report()
[Fact] void Logs_load_async_and_clear_error_on_success()
[Fact] void Cancel_shows_dang_huy_immediately()
```
- [ ] **Step 2:** Run `dotnet test tests/Installer.App.Tests`. Expect FAIL.
- [ ] **Step 3:** Implement. Load `frontend-design` before editing XAML.
- [ ] **Step 4:** Make the tests pass. The build must give 0 warnings.
- [ ] **Step 5:** Commit with the message `feat(app): bundles UI, admin scan history, async logs`.

---

### Task 14: Backlog sweep, checklist, build, docs

**Files:**
- Modify:
  - `Scanning/KeywordFileScanner.cs`
  - `Crypto/PackageCrypto.cs` (+ `Decrypt(Stream, Stream, byte[], CancellationToken)` overload)
  - `Install/InstallService.cs` (decrypt with ct; extract per entry with ct)
  - `Install/ZipInstaller.cs` (delete files it created on cancel or failure)
  - `Vault/PackageBuilder.cs` (quote-aware MSI silent_args check)
  - `build/build-portable.ps1`
  - `docs/e2e-checklist.md`
  - `samples/7zip/README.md`
  - `CLAUDE.md`
- Test: additions to the corresponding test files

**Interfaces:** No new public API, apart from the `Decrypt` overload with a CancellationToken. The existing overload delegates to it with `CancellationToken.None`.

- [ ] **Step 1: Write failing tests**
```csharp
[Fact] void Keyword_scan_enters_cloud_placeholder_dirs_but_skips_junctions()  // junction skipped; a normal dir with ReparsePoint attr but LinkTarget == null (simulate via interface/helper `ShouldSkipDir(FileSystemInfo)`) is entered
[Fact] void Decrypt_observes_cancellation_between_chunks()
[Fact] void Zip_cancel_removes_files_it_created_but_not_preexisting()
[Fact] void Msi_silent_args_quote_aware()   // INSTALLDIR="C:\My -x" accepted; /qn rejected
```
- [ ] **Step 2:** Run the RED check. Expect FAIL.
- [ ] **Step 3:** Implement the items:
  - Keyword scan: own recursion; skip a directory only when `LinkTarget != null`.
  - Decrypt: check `ct` before each chunk.
  - InstallService: ZipArchive extraction per entry with `ct`, keeping the .NET zip-slip safety by validating that each entry's full path stays under the destination.
  - ZipInstaller: track the files it creates and delete them on failure or cancel.
  - Quote-aware tokenizer for silent_args: tokens split on whitespace outside double quotes.
  - Build script: reject passwords containing `"` with the message `"Mật khẩu không được chứa dấu ngoặc kép (\")"`.
  - README: double the backslashes.
  - Checklist:
    - use the visible texts `"Kho bị sửa đổi, không thể sử dụng."` and `"KMS host = 127.0.0.2"`;
    - add items: rename-workspace attempt (expect Access denied), junction ancestor, real MSI uninstall, 3-package queue + cancel, bundle apply, icons, build ≤ 120 MB, scan history re-open.
  - CLAUDE.md: update the status line, commands and architecture bullets for the new pieces (workspace location, key seam, marker, uninstall, queue).
- [ ] **Step 4:** Run the full suite. Run the build script into scratch with `-InitVault -WithDemo` and check the size is ≤ 120 MB. Do not launch the exe, and delete the scratch output.
- [ ] **Step 5:** Commit with the message `chore: backlog sweep (cancellable decrypt/extract, keyword scan, zip cleanup), checklist and docs`.

---

## Self-Review (done)

- **Spec coverage:**

  | Req | Task(s) |
  |---|---|
  | 1, 2 | T1 |
  | 3 | T2, T7 |
  | 4 | T3 |
  | 5 | T4 |
  | 6 | T5 |
  | 7 | T5 |
  | 8, 9, 10 | T10 |
  | 11 | T9, T13 |
  | 12 | T11 |
  | 13 | T8 |
  | 14 | T8, T11 |
  | 15–18 | T11 |
  | 19 | T12, T13 |
  | 20 | T13 |
  | 21, 22 | T7, T11 |
  | 23 | T6 |
  | 24 | T7 |
  | 25 | T1, T14 |

  Edge-case table: covered across T1, T2, T7, T11, T13 and T3/T5 (legacy vault).
- **Type consistency:** `FindForPackage`, `UninstallService.CanUninstall/UninstallAsync`, `QueueInstallViewModel`, `ScanReportViewModel.ForReport`, `BundleResolver.Resolve`, `IRepositorySource.GetPackageKeyAsync/GetDocsKeyAsync` and `ScanHistoryItem` are used with the same signatures everywhere.
- **Review Focus:** each of the 5 lines has a test in its owning task. Line 1 → T3/T5, line 2 → T1, line 3 → T11, line 4 → T2, line 5 → T7/T8.

---

## Addendum 2026-11-12: Tasks 15–19 (spec-1.1 requirements 26–33)

Execution order: 15, 16, 17, 18, 19, then Task 14 last.

### Addendum Global Constraints
- **VersionStatus labels.** These replace the Plan 1 labels:

  | VersionStatus | Label |
  |---|---|
  | NotInstalled | "Chưa cài" |
  | Older | "Cần cập nhật" |
  | Equal | "Đã cài" |
  | Newer | "Máy có bản mới hơn" |
  | Incomparable | "Đã cài (không rõ phiên bản)" |

- **New strings (verbatim):**
  - "Cấu hình sau cài lỗi"
  - "Script trước khi cài lỗi"
  - "Bỏ chọn tất cả"
  - "đã cài trên máy"
  - "Lịch sử thiết bị lưu trữ"
  - Internet column values: "Có" / "Chỉ nội bộ" / "Không rõ"
  - Conclusion texts:
    - "Máy đã từng kết nối internet: Có — lần gần nhất {0:dd/MM/yyyy HH:mm}"
    - "Có dấu hiệu gián tiếp — lần gần nhất {0:dd/MM/yyyy HH:mm}"
    - "Chưa thấy bằng chứng (nhật ký có thể đã bị xóa hoặc ghi đè)"
  - Format dates with InvariantCulture.
- **New allowed package:** `System.Diagnostics.EventLog` 8.0.1 (Microsoft), for EventLogReader. Add it to Installer.Core only.
- **Script interpreters never resolve through PATH.** Use these exact command lines:
  - PowerShell: `%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "<path>"`
  - cmd: `%SystemRoot%\System32\cmd.exe /c "<path>"`, with the path quoted.
- **Log parsing.** When parsing the event log and the setupapi log, read structured properties or fixed English log markers. Never parse localized message text.

### Task 15: Package editor form (add and edit software without hand-written manifests)

**Files:**
- Create:
  - `src/Installer.Core/Vault/PackageDraft.cs` (the record plus `PackageSource.Create(PackageDraft, string tempDir) → string folder`)
  - `src/Installer.Core/Platform/InstallerInfoReader.cs`
  - `src/Installer.App/ViewModels/PackageEditorViewModel.cs`
  - `src/Installer.App/Views/PackageEditorView.xaml`
- Modify: `AdminViewModel.cs`, `AdminView.xaml`, `AppServices.cs`.
- Tests: `tests/Installer.Core.Tests/Vault/PackageSourceTests.cs`, `Platform/InstallerInfoReaderTests.cs`, `tests/Installer.App.Tests/PackageEditorViewModelTests.cs`.

**Interfaces:**
- `record PackageDraft(string Id, string Name, string Version, InstallerType Type, string InstallerPath, string SilentArgs, string? TargetDir, int TimeoutSec, DetectRule Detect, List<string> ExtraFiles, List<string> DocFiles, string? IconPath, string? PreScriptPath, string? PostScriptPath, int ScriptTimeoutSec, List<RuleSpec> Rules, UninstallSpec? Uninstall)`.
- `PackageSource.Create` writes the existing manifest format into `tempDir`:
  - The installer and every ExtraFile go into `installer\`, file name only. Duplicate names throw InvalidDataException.
  - Docs go into `docs\`.
  - The icon is written as `icon.png`.
  - Scripts go into `scripts\`, with manifest fields `pre_script` / `post_script`. Task 16 consumes these fields; this task only writes them.
  - It returns the folder. The editor then calls the existing `VaultAdmin.AddPackage(folder)` or `UpdatePackage(id, folder, keepOld)`, and deletes the temp folder in `finally`.
- `InstallerInfoReader.Read(string path) → (string? Name, string? Version, string? ProductCode)`:
  - `.msi`: use P/Invoke `MsiOpenPackageExW(path, 1 /*IGNOREMACHINESTATE*/)`, then `MsiGetProductPropertyW` for ProductName, ProductVersion and ProductCode, then `MsiCloseHandle`.
  - `.exe`: use `FileVersionInfo` (ProductName, ProductVersion).
  - Any other file type, or any failure, returns nulls.
  - It never executes the file.
- `PackageEditorViewModel(PackageEntry? existing, Func<string?> pickFile, Func<IReadOnlyList<string>> pickFiles, Func<PackageDraft, Task> save, Action onCancel)`. Also inject `Func<string, (string?, string?, string?)> readInfo` for tests.
  - Fields bind to the draft.
  - Picking the installer pre-fills Name, Version and Id when they are empty. Id is Name lower-cased, with every character outside `[a-z0-9._-]` replaced by '-'. For an MSI it also pre-fills Detect.ProductCode.
  - Type is inferred from the file extension.
  - Save validates the following and shows errors in `Error`:
    - Name is set.
    - Id matches the regex `^[A-Za-z0-9._-]+\z`.
    - Version is non-blank.
    - An installer has been chosen.
  - Editing an existing package pre-fills from the PackageEntry. The installer must be re-picked, and the form says so.
- Admin "Gói" tab:
  - Buttons "Thêm phần mềm" and "Sửa" open the editor (navigate).
  - The old folder-based add stays, renamed "Thêm từ thư mục", for advanced use.

**Tests:**
- PackageSource writes a manifest that `PackageBuilder.Build` accepts, and the extra file lands in `installer\`.
- Duplicate extra file names are rejected.
- InstallerInfoReader returns a non-null ProductVersion for `%SystemRoot%\System32\notepad.exe` and nulls for a text file.
- Editor: pre-fill from a fake reader, validation errors, and Save calls `save` with the draft.

Load `frontend-design` before writing XAML. Render the screenshot `admin-3-editor.png` to scratchpad/ui-preview with a temporary test; do not commit the screenshot.

**Commit:** `feat: package editor form with version prefill and extra files`

### Task 16: Pre/post configuration scripts and script-only packages

**Files:**
- Create: `src/Installer.Core/Install/ScriptRunner.cs`.
- Modify:
  - `Model/Catalog.cs`: add trailing `string? PreScript = null, string? PostScript = null, int ScriptTimeoutSec = 600` to PackageEntry, and add `InstallerType.Script`.
  - `Vault/PackageBuilder.cs`:
    - add the manifest fields;
    - zip `scripts\`;
    - for the Script type, require installer_file to be a script in `scripts\`;
    - validate script extensions: .ps1, .cmd, .bat.
  - `Install/InstallService.cs`.
  - `Install/InstallTypes.cs`: the factory maps Script → ScriptRunner.
  - `Install/UninstallService.cs`: the Script type gets no plan unless it has an explicit command.
- Tests: `ScriptRunnerTests.cs`, plus additions to `InstallServiceTests` and `VaultAdminTests`.

**Interfaces:**
- `ScriptRunner : IInstallerRunner`:
  - Runs `.ps1`, `.cmd` and `.bat` with the exact command lines from the Global Constraints.
  - WorkingDirectory = the script's folder; CreateNoWindow.
  - Captures stdout and stderr, keeping the last 4000 characters.
  - Exit code 0 → Success; any other code → Failed with "Lỗi cài đặt (mã {code})".
  - On timeout, kill the process tree and return Timeout.
  - `InstallOutcome.Detail` = the captured output.
- InstallService runs the steps in this order:
  1. pre_script. If it fails, the outcome is Failed with "Script trước khi cài lỗi", and the installer does not run.
  2. The installer. For the Script type there is no separate installer: the installer_file is the script itself and runs via ScriptRunner.
  3. post_actions.
  4. post_script. If it fails, keep Success/RebootRequired, append " (Cấu hình sau cài lỗi)" to Message, and put the output into Detail.
  5. The marker.
  6. The log.
- Scripts run from the extracted package workspace (`pkg\scripts\`).

**Tests:**
- Real `.cmd` scripts in a temp dir:
  - exit 0
  - exit 3
  - output is captured
  - timeout, using `ping -n 30 127.0.0.1`
- A `.ps1` script that writes a file.
- A pre-script failure stops the runner (the FakeRunner is not called).
- A post-script failure keeps Success, with the warning.
- A Script-type package installs and writes the marker.
- The manifest rejects `.exe` as a script.

**Commit:** `feat(core): pre/post configuration scripts and script-only packages`

### Task 17: Status wording, auto-apply bundles, clear selection

**Files:**
- Modify: `src/Installer.App/Converters/DisplayText.cs`, `ViewModels/PackageListViewModel.cs`, `Views/PackageListView.xaml`, and the affected App tests.
- Update the Plan 1 label tests deliberately to the new labels.

**Interfaces:**
- Use the new labels from the Addendum Global Constraints.
- Changing `SelectedBundle` applies the bundle immediately. Remove `ApplyBundleCommand` and its button.
- Applying a bundle ticks only rows that are Allowed and have VersionStatus NotInstalled or Older.
- A row skipped because it is already installed gets the notice `"{name}: đã cài trên máy"`.
- `ClearSelectionCommand` ("Bỏ chọn tất cả") unticks every row and clears the bundle notices.
- Choosing an empty or null bundle clears bundle-order mode only.

**Tests:**
- The new labels.
- Selecting a bundle ticks only NotInstalled/Older rows and lists the installed ones.
- A manual tick is still allowed after a bundle is applied.
- ClearSelection.

Re-render `pkg-4-bundle.png`.

**Commit:** `feat(app): clearer status wording; bundles apply on selection; clear selection`

### Task 18: USB storage history

**Files:**
- Create, in Core:
  - `Platform/IEventLogReader.cs` and `Platform/EventLogReader.cs` (using System.Diagnostics.EventLog)
  - `Platform/IFileTextReader.cs` (reads text files with FileShare.ReadWrite)
  - `Scanning/UsbStorageHistoryScanner.cs`
- Modify:
  - `Scanning/ScanReport.cs`: trailing `List<UsbStorageRecord>? UsbHistory = null`.
  - `MachineScanner.cs`: add a new phase, isolated like the others.
  - App `ScanReportViewModel` and its view: add a section "Lịch sử thiết bị lưu trữ" in the Thiết bị ngoại vi tab.
  - `AppServices.cs`.
- Tests: `UsbStorageHistoryScannerTests.cs`.

**Interfaces:**
- `record EventRecordInfo(int Id, DateTime TimeCreated, IReadOnlyList<object?> Properties)`.
- `interface IEventLogReader { IReadOnlyList<EventRecordInfo> Read(string logName, int[] ids, int max = 2000); }`. A missing or disabled log returns an empty list. It never throws.
- `record UsbStorageRecord(string FriendlyName, string Serial, string DeviceId, DateTime? FirstConnected, DateTime? LastConnected)`.
- Data sources:
  - **Device list:** `HKLM\SYSTEM\CurrentControlSet\Enum\USBSTOR\<Disk&Ven..>\<serial>`. Read FriendlyName. The serial is the subkey name without its trailing `&0`.
  - **FirstConnected:** in `%SystemRoot%\INF\setupapi.dev*.log`, find the `>>>  [Device Install` lines that contain that `USBSTOR\...\<serial>`. Take the earliest `>>>  Section start yyyy/MM/dd HH:mm:ss.fff` that follows one of them.
  - **LastConnected:** the latest of these:
    - `Microsoft-Windows-Partition/Diagnostic` event 1006 matching the serial;
    - `Microsoft-Windows-Kernel-PnP/Configuration` events 400/410 whose device-instance property matches.
  - A missing value is null, and the UI shows "—".
- Before coding the parser, the implementer must dump one real event of each kind on this machine (read-only) to confirm the property positions, and record them in the report.

**Tests:**
- A fake registry, fake setupapi text and fake events produce the expected records.
- Malformed log lines are skipped.
- No events → LastConnected is null.
- A Partition event without a serial match is ignored.

Screenshot: `scan-7-usb.png`.

**Commit:** `feat: USB storage connection history in the scan report`

### Task 19: Internet connection evidence

**Files:**
- Create: `src/Installer.Core/Scanning/InternetEvidenceScanner.cs`.
- Modify:
  - `NetworkProfile`: trailing `bool? HadInternet = null`, set in a post-pass.
  - `ScanReport`: trailing `InternetEvidence? Internet = null`.
  - `MachineScanner`.
  - App `ScanReportViewModel` and the Mạng tab: add an "Internet" column and a conclusion line at the top.
  - `AppServices.cs`.
- Tests: `InternetEvidenceScannerTests.cs`.

**Interfaces:**
- `record EvidenceItem(string Source, DateTime Time, string Text)`.
- `enum InternetVerdict { Yes, Indirect, NoEvidence }`.
- `record InternetEvidence(InternetVerdict Verdict, DateTime? LastSeen, List<EvidenceItem> Items)`.
- **Strong evidence (→ Yes):**
  - A `Microsoft-Windows-NetworkProfile/Operational` event 10000 whose connectivity property has an internet flag: NLM_CONNECTIVITY IPV4_INTERNET 0x40 or IPV6_INTERNET 0x400.
  - It also sets HadInternet on the profile with that name:
    - flag seen → `true`;
    - profile seen only without the flag → `false`, shown as "Chỉ nội bộ";
    - profile never seen → null, shown as "Không rõ".
  - A `Microsoft-Windows-NCSI/Operational` capability event that reports Internet capability.
- **Indirect evidence (→ Indirect, used only when there is no strong evidence):**
  - System log `Microsoft-Windows-WindowsUpdateClient` events 19/43/44.
  - `Microsoft-Windows-Time-Service` sync events whose peer is not a private or LAN address.
- Before coding, the implementer dumps one real event per source on this machine to confirm the property positions, and records them.
- The conclusion texts are listed in the Addendum Global Constraints.

**Tests:**
- A strong internet flag → Yes, and HadInternet is set per profile name.
- Only Windows Update events → Indirect.
- Nothing → NoEvidence.
- A local-only profile → false.
- A Time-Service peer with a private IP is ignored.

Screenshot: re-render `scan-3-mang.png`.

**Commit:** `feat: internet connection evidence per network and overall verdict`


## Addendum 2 (2026-11-12): Tasks 20–23 (spec-1.1 requirements 34–39)

Execution order: 20, 21, 22, 23, then a demo build for the user, then Task 14 last.

### Addendum 2 Global Constraints
- **New strings (verbatim):**
  - "Đã nhận diện: {0}". {0} is one of "MSI", "Inno Setup", "NSIS", "WiX Burn", "InstallShield", "Gói zip", "Chỉ script".
  - "Không nhận diện được loại bộ cài — hãy nhập tham số cài ngầm"
  - "Nâng cao"
  - "Gỡ chưa hoàn tất"
  - "Bản mới nhất"
  - Tab and heading names: "Phần mềm" (was "Gói"), "Bộ cài đặt" (was "Bộ gói").
- **Silent install arguments per kind** (prefilled; the admin may edit them under "Nâng cao"):

  | InstallerKind | Install args | Silent uninstall (derived from UninstallString) |
  |---|---|---|
  | Msi | (none; MsiInstaller adds /qn) | msiexec /X{GUID} via the existing MSI route |
  | Inno | `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART` | `<UninstallString> /VERYSILENT /SUPPRESSMSGBOXES /NORESTART` |
  | Nsis | `/S` | `<UninstallString> /S` |
  | Burn | `/quiet /norestart` | `<UninstallString>`, plus `/uninstall` if missing, plus ` /quiet /norestart` |
  | InstallShield | `/s /v"/qn"` | not supported (null plan) |
  | Unknown | empty, plus the "Không nhận diện được…" message | QuietUninstallString only |

- **UI wording:** In user-visible text, "gói" means one software item, and it becomes "phần mềm". Two exceptions keep their words: "Gói zip" (the kind name) and `Strings.PackageCorrupt`.
- **Downloads:** Allowed only from official vendor domains. Every file is pinned by SHA-256. Downloaded installers are never committed, and they are never executed by tests.

### Task 20: Installer kind detection and silent-argument prefill

**Files:**
- Create:
  - `src/Installer.Core/Model/InstallerKind.cs`, with `enum InstallerKind { Unknown, Msi, Inno, Nsis, Burn, InstallShield, Zip, Script }`.
  - `src/Installer.Core/Platform/InstallerKindDetector.cs`.
  - `samples/demo-installers.json`.
  - `build/fetch-demo-installers.ps1`.
- Modify:
  - `PackageEntry`: trailing `InstallerKind Kind = InstallerKind.Unknown`.
  - `PackageDraft` plus the manifest field `installer_kind`. Serialize it the same way as InstallerType. Old catalogs load as Unknown.
  - `PackageBuilder`, `PackageEditorViewModel`, `PackageEditorView.xaml`.
- Tests: `InstallerKindDetectorTests.cs`, plus additions to the editor and PackageSource tests.

**Interfaces:**
- `InstallerKindDetector.Detect(string path) → InstallerKind`:
  - Read the bytes only; never execute the file. Any I/O failure returns Unknown.
  - `.msi` → Msi, `.zip` → Zip, `.ps1`/`.cmd`/`.bat` → Script.
  - For `.exe`, check in this order:
    1. **Burn:** a PE section named `.wixburn`. Parse the PE section table.
    2. **Inno:** the ASCII marker `Inno Setup Setup Data`, or the manifest name `JR.Inno.Setup`.
    3. **NSIS:** `Nullsoft.NSIS.exehead` or `NullsoftInst`.
    4. **InstallShield:** `InstallShield` in the FileVersionInfo strings, or in the manifest.
    5. Otherwise Unknown.
  - Stream the file in chunks, with marker overlap across chunk boundaries. Limit the scan to the first 32 MB.
  - The implementer confirms every marker against the real samples from `fetch-demo-installers.ps1`, and records the results in the report.
- `static string SilentArgsFor(InstallerKind)` follows the table above.
- `samples/demo-installers.json` is a list of `{ id, name, version, kind, url, sha256, file }`. Contents:
  - 7-Zip x64 MSI (7-zip.org)
  - PuTTY x64 MSI (the.earth.li)
  - Notepad++ x64 installer (github.com/notepad-plus-plus), NSIS
  - VLC win64 (videolan.org), NSIS
  - Git for Windows 64-bit (github.com/git-for-windows), Inno
  - Inno Setup itself (jrsoftware.org), Inno
  - .NET Desktop Runtime 8 x64 (Microsoft's official download host), Burn
  - Pin current stable versions. Compute each SHA-256 from the official download. This is trust-on-first-use, and the report must say so.
- `fetch-demo-installers.ps1 -Out <dir>`:
  - Download each file that is missing, then verify its SHA-256. A mismatch deletes the file and fails.
  - Skip files that are already present and verified.
  - Print a size summary.
- Editor:
  - Picking an installer sets `Kind` and shows "Đã nhận diện: {0}". It fills SilentArgs from `SilentArgsFor` when SilentArgs is empty, or when SilentArgs still equals the previous kind's default.
  - Unknown shows the "Không nhận diện được…" text as a warning. Save is still allowed.
  - SilentArgs, TargetDir and TimeoutSec move into a collapsed "Nâng cao" Expander.
  - The detector is injected, so tests can supply a fake.

**Tests:**
- Synthetic byte files with each marker give the expected kind, including a marker that straddles a chunk boundary.
- A minimal PE with a `.wixburn` section gives Burn.
- A text file gives Unknown.
- notepad.exe gives Unknown.
- The editor shows the prefill and the warning text.
- Manifest round-trip: `installer_kind` is preserved, and an old manifest without it gives Unknown.

**Commit:** `feat: detect installer kind and prefill silent arguments`

### Task 21: Automatic installed-detection and uninstall

**Files:**
- Modify:
  - `InstalledAppsScanner`: add `SnapshotMachineKeys()` and a marker-key lookup.
  - `InstallMarker`: optional value `UninstallKey` = `"64|<subkey>"` or `"32|<subkey>"`.
  - `InstallService`, `UninstallService`.
  - `PackageEditorViewModel` and the XAML.
  - `Strings.cs`.
- Tests: additions to `InstallServiceTests`, `UninstallServiceTests`, `InstalledAppsScannerTests`, `InstallMarkerTests` and the editor tests.

**Behaviour:**
- **Snapshot on install:**
  - For Exe/Msi installs, take the HKLM Uninstall subkey set (both views) before running the installer.
  - After Success or RebootRequired, compute the new keys as after minus before:
    - exactly one new key → use it;
    - several → use the first whose DisplayName matches `Detect.DisplayNameRegex`, otherwise the first with an UninstallString;
    - none (an in-place reinstall or upgrade) → use the HKLM row found by `Find(Detect)`.
  - Write the result as the marker's `UninstallKey`.
  - Snapshot failures never fail the install.
- **Detection:** `FindForPackage` first returns the real HKLM row named by the marker's `UninstallKey`, when that key still exists. This is a normal row, not IsMarker, so uninstall can use it. Then it returns the `Find(Detect)` rows, without duplicates. The marker-only fallback is unchanged.
- **Auto detect rule at add time:**
  - MSI: ProductCode is set automatically, and the field is hidden.
  - Exe: when DisplayNameRegex is empty, set it to `"^" + Regex.Escape(name) + "(?![A-Za-z])"`. `name` is the FileVersionInfo ProductName, with a trailing version token stripped.
  - The DisplayNameRegex field moves into "Nâng cao". The "Mã sản phẩm MSI" field is removed from the UI, but its value is kept on edit.
- **Uninstall:**
  - The "Cách gỡ cài đặt" section is removed from the editor.
  - On edit, an existing `Uninstall` spec is preserved unchanged. New packages save `Uninstall = null`.
  - `Resolve` order:
    1. an explicit legacy spec, as today;
    2. zip;
    3. msi;
    4. HKLM QuietUninstallString, as today;
    5. a plan derived from the HKLM `UninstallString`: msiexec with a GUID goes to the MSI route; otherwise use the per-kind table in the Global Constraints. An Inno uninstaller is also recognised by the exe name `^unins\d{3}\.exe$`, whatever the Kind.
  - The derived command goes through the existing `ValidExe`. HKCU rows are never used.
- **Completion:**
  - Some uninstallers (Inno, NSIS) copy themselves to %TEMP% and return immediately.
  - So after a command plan exits with a success code, poll until the package's HKLM Uninstall key disappears. Poll every 2 s, up to min(TimeoutSec, 120) s.
  - If the key is still there, the outcome is Failed with "Gỡ chưa hoàn tất".
  - Make the clock and the key check injectable, so tests do not sleep.
  - On success, remove the marker as today.

**Tests:**
- The snapshot diff picks the new key and writes it to the marker.
- Several new keys → the regex match wins.
- No new key → the Find row is used.
- FindForPackage returns the marker-key row.
- Uninstall derives Inno/NSIS/Burn arguments from an UninstallString.
- An `unins000.exe` name is treated as Inno.
- InstallShield → null plan.
- The poll times out → "Gỡ chưa hoàn tất".
- The key disappears → Success.
- The editor no longer exposes ProductCode or the uninstall options, and the edit round-trip keeps both.

**Commit:** `feat: remember installed uninstall entry and derive silent uninstall automatically`

### Task 22: Bundle picker, wording and login fingerprint

**Files:**
- Modify: `AdminViewModel.cs` and `AdminView.xaml` (the bundle editor), the user-visible strings listed below, and `LoginView.xaml` / `LoginViewModel.cs`.
- Tests: the AdminViewModel bundle tests and the LoginViewModel tests.

**Behaviour:**
- **Bundle editor:** the `EditItems` text box and `ParseItems` are replaced by `ObservableCollection<BundlePickRow>`.
  - Each `BundlePickRow` has `PackageId`, `Name`, a bool `IsSelected`, `Versions` (the first entry is exactly "Bản mới nhất", then that id's versions, newest first), `SelectedVersion`, and `Order`.
  - There is one row per distinct package id in the vault.
  - Order: selected rows keep their install order, and "Lên"/"Xuống" buttons move the selected row.
  - Save builds a `BundleItem(id, null)` for "Bản mới nhất", otherwise `BundleItem(id, version)`.
  - Loading a bundle ticks its items, with their pinned versions.
  - A pinned version that no longer exists still appears in the version list with the suffix " (không còn trong kho)", so Save keeps it unchanged and the VaultAdmin validation reports the problem.
- **Wording:** every user-visible "gói" that means one software item becomes "phần mềm". This covers AdminView, PackageListView, PackageEditorView, QueueInstallView, the AdminViewModel status messages, the PackageListViewModel prompts, the QueueInstallViewModel progress text and `Strings.NoUninstall`.
  - "Bộ gói" becomes "Bộ cài đặt" everywhere.
  - "Gói {0}" in the package list version tag becomes "Kho {0}".
  - Keep "Gói zip" and `Strings.PackageCorrupt` unchanged.
  - Update the tests that assert these strings.
- **Login:** remove the fingerprint line from LoginView, and remove `FingerprintText` if nothing else uses it. AdminView keeps "Mã kho: …".

**Tests:**
- Picker save produces the right items, with order and pins.
- Load then save is a round-trip.
- "Bản mới nhất" gives a null version.
- A missing pinned version is preserved.
- The login VM no longer exposes the fingerprint.

Load `frontend-design` before writing XAML, and render `admin-4-bundle.png`.

**Commit:** `feat: bundle picker from vault software; wording phần mềm / bộ cài đặt; fingerprint only in admin`

### Task 23: Demo vault with many real installers

**Files:**
- Modify: `build/build-portable.ps1`. With `-WithDemo`, it also calls `fetch-demo-installers.ps1 -Out <repo>\samples\.cache\installers` (gitignored). Then, for each entry, it writes a temporary manifest using the kind's silent args (an MSI gets its ProductCode from InstallerInfoReader through the Packager), and runs `Packager add-package`.
- Create:
  - a script-only demo package `samples/demo-script/`. Its PowerShell script writes `%ProgramData%\SecureInstallerDemo\script-ok.txt`.
  - one demo bundle "Văn phòng cơ bản", containing 7-Zip and Notepad++.
- Also add a Packager option, or a build-script step, that adds a bundle from JSON. Reuse the existing `add-bundle` command if it exists.
- `-WithDemo` without network access: print a warning, then continue with only the offline packages (demo-notepad zip and demo-script).

**Tests:**
- Run the script into scratchpad with `-InitVault -WithDemo -AdminPassword`.
- The Packager `list`, or reading the catalog, shows at least 9 packages and the bundle.
- Record the sizes in the report.
- Do not install anything on this machine.

**Commit:** `feat: demo vault with real MSI/Inno/NSIS/Burn installers and a demo bundle`


## Addendum 3 (2026-11-12): Tasks 24–27 (spec-1.1 requirements 40–44)

Execution order: 24, 25, 26, 27, then a demo build, then Task 14 last.

### Addendum 3 Global Constraints
- New strings (verbatim):
  - "Script gỡ"
  - "Thêm thư mục"
  - "Giữ"
  - "Thay"
  - "Desktop của mọi người dùng"
  - "Downloads của mọi người dùng"
  - "Tất cả ổ dữ liệu (trừ ổ Windows)"
  - "Tất cả phần mềm"
  - "Bộ cài đặt"
  - "Cài bộ này"
  - "Đã chọn {0} phần mềm"
  - "Hủy chọn"
  - "Cài các mục đã chọn ({0})"
- Scan path tokens are stored in `KeywordScanConfig.Paths`: `{desktop}`, `{downloads}` and `{data-drives}`. Older builds treat them as folders that do not exist, which is harmless.

### Task 24: Accurate detection and uninstall (bugs seen on demo 1.3)

**Observed on the user's machine:**
- **.NET Desktop Runtime (Burn):**
  - The install created 5 HKLM keys.
  - The marker stored the hidden child MSI `64|{5F1E…}` (SystemComponent=1). It should have stored the visible bundle `32|{de6c…}`, whose QuietUninstallString is `/uninstall /quiet`.
  - Uninstall therefore removed only the child, and the poll reported "Gỡ chưa hoàn tất".
- **Bit4id Universal MW:**
  - It was already installed before the app installed it, so no new key appeared.
  - The auto regex `^<ProductName>` did not match the DisplayName "Bit4id - Universal MW 1.4.10.839". The key is the WOW6432Node key "Bit4id - Universal MW (x)", with UninstallString `...\uninst.exe` (NSIS).
  - The result was no row, so the app showed "không hỗ trợ gỡ".
- **demo-script (Script):** has no uninstall plan, by design.

**Changes:**
- `InstalledApp`: add a trailing `bool SystemComponent = false`, read from the `SystemComponent` DWORD (1 = hidden).
- `InstalledAppsScanner`:
  - `Find` skips hidden rows for regex matches. An exact ProductCode match still counts.
  - `PickNewKey` ignores hidden keys.
  - `FindForPackage`: when the marker key and `Find(Detect)` give nothing usable, fall back to a visible HKLM row that meets both conditions:
    - its DisplayVersion equals `pkg.Version` (VersionComparer equality);
    - its DisplayName shares a word of at least 3 letters with `pkg.Name` (case-insensitive).
  - `PickNewKey` uses the same fallback when no new key appears.
- `UninstallService`: the poll waits only for the row the plan targets, not for every matched row.
- The editor's auto regex becomes unanchored: `(?<![A-Za-z0-9])` + Regex.Escape(name) + `(?![A-Za-z])`.
- **Script-only uninstall:**
  - `PackageEntry` gets a trailing `string? UninstallScript = null`. The manifest field is `uninstall_script`, and the script is stored in `scripts\`.
  - The editor gets a "Script gỡ" row, in the same picker style as the pre/post scripts.
  - For `InstallerType.Script`, Resolve yields a ScriptPlan:
    1. Decrypt the package to a TempWorkspace.
    2. If an uninstall script is present, run it via ScriptRunner.
    3. Remove the marker.
  - Without a script, it only removes the marker and reports Success.
- Tests reproduce the three cases with the exact registry data above.

**Commit:** `fix: skip hidden uninstall entries, unanchored name match, version fallback, script uninstall`

### Task 25: Edit software without re-picking files; folder extras
- **Edit mode:** `PackageEditorViewModel` lists the existing files from the entry and its blob manifest: the installer, the extras (relative paths), the docs, the scripts and the icon.
  - Each row offers "Giữ" (the default), "Thay" (pick a replacement) or remove.
  - New files can be added.
- **Save with no file change:** call `VaultAdmin.UpdatePackageInfo(id, version, PackageEntry updated)`.
  - It replaces only the metadata fields.
  - It keeps BlobFile, Sha256, KeyB64, DocsKeyB64 and BlobSize.
  - It re-signs the catalog.
- **Save with any file change:**
  1. Decrypt the existing package and docs into a TempWorkspace, using the existing decrypt and extract code.
  2. Apply the changes to that folder.
  3. Write the manifest via PackageSource.
  4. Call the existing `UpdatePackage(id, folder, keepOld:false)`.
  5. Delete the workspace in `finally`.
- **"Giữ cả bản cũ" (keepOld)** requires a newly picked installer. Otherwise it is disabled, with a hint.
- **Extras:**
  - "Thêm thư mục" adds a folder. Its files keep their relative paths under `installer\<folder name>\…`.
  - Duplicates by relative path are rejected.
  - Extras are never executed.
- **Tests:**
  - A metadata-only edit keeps the blob and changes the args.
  - Replacing one extra re-packs and keeps the others.
  - Folder extras keep their structure.
  - keepOld is disabled without a new installer.

**Commit:** `feat: edit software keeping existing files; folder extras`

### Task 26: Machine-independent scan locations
- `KeywordFileScanner` expands the tokens:
  - `{desktop}` → every `C:\Users\<profile>\Desktop` and `…\OneDrive*\Desktop`, plus `C:\Users\Public\Desktop`;
  - `{downloads}` → every profile's `Downloads`;
  - `{data-drives}` → every ready `DriveType.Fixed` root except the Windows drive.
- Profiles come from enumerating the Users folder under `%SystemDrive%`. Skip Default, All Users, Default User and reparse points.
- Admin "Cấu hình quét":
  - Three CheckBoxes, bound to the tokens.
  - The paths TextBox shows only the other lines.
  - Save merges them back.
- **Tests:**
  - Token expansion with a fake root folder.
  - The checkboxes round-trip through Paths.

**Commit:** `feat: scan desktop, downloads and all data drives on any machine`

### Task 27: Main screen tabs, select-all, action bar
- `PackageListView` gets a TabControl with two tabs.
  - **"Tất cả phần mềm":**
    - the existing list, without the bundle combo;
    - a header CheckBox that ticks every installable row (NotInstalled/Older, not blocked); when all installable rows are already ticked, it clears them.
  - **"Bộ cài đặt":**
    - one card per bundle, showing the name, the description, and each item with its status label and skip reason;
    - a "Cài bộ này" button that queues the installable items, with the same rules and notices as today's bundle selection.
- **Bottom action bar**, visible only when at least one row is ticked: "Đã chọn {0} phần mềm", "Hủy chọn", and the primary "Cài các mục đã chọn ({0})".
- **Header, top right:** "Xem lại báo cáo quét" and "Quản trị" (admin only), both as secondary buttons.
- Remove the old "Bỏ chọn tất cả" button and the top "Cài các mục đã chọn" button.
- **Tests:**
  - Header select-all and clear.
  - "Cài bộ này" queues only installable items.
  - Action bar visibility.
- Load `frontend-design`, and render `pkg-1-list.png` and `pkg-4-bundle.png`.

**Commit:** `feat: main screen tabs for software and bundles, select-all, bottom action bar`

---

## Addendum 4 (2026-11-16): list filter and package visibility (approved by the user)

**Upgrade path (no code):** a new app version is applied by copying the old `SecureInstaller\vault` folder over the new build. Zipping the vault saves nothing because packages are already compressed and encrypted.

### Filter, counts and sort on "Tất cả phần mềm"

```
 Lọc:  ☑ Toàn bộ 12   ☐ Chưa cài 5   ☐ Cần cập nhật 3   ☐ Đã cài 4
 ☐  Google Chrome        Chưa cài              [Cài đặt]
 ☐  LibreOffice          Cần cập nhật · 24.8   [Cài đặt]
 ☐  7-Zip                Đã cài · 26.06        [Cài đặt (mờ)] [Gỡ]
```

- Multi-select check boxes with a count next to each label. "Toàn bộ" is on by default; ticking a specific state clears it; clearing every specific state turns it back on.
- Groups: Chưa cài = NotInstalled; Cần cập nhật = Older; Đã cài = Equal, Newer and Incomparable.
- Sort: Chưa cài and Cần cập nhật first, then Đã cài; by name inside a group. The list re-sorts after an install or uninstall queue finishes.

### Admin: which packages users see

```
 Phần mềm            Phiên bản   Hiện
 Google Chrome       157.0       ☑
 Công cụ nội bộ       2.1        ☐   ← hidden from the install list
```

- New trailing field `PackageEntry.Hidden` (default false, so older catalogs load as visible). The check box saves at once (`VaultAdmin.UpdatePackageInfo`).
- Hidden packages are not shown, not counted and not installable from the main screen; a bundle item that points at one is skipped with the reason "Phần mềm đang ẩn".

### Revision (2026-11-16, approved): coloured pill filters

Replaces the check-box row. One row of rounded toggle buttons, each with a coloured dot, label and count:

```
 Lọc:  ( ● Toàn bộ 12 )  ( ● Chưa cài 5 )  ( ● Cần cập nhật 3 )  ( ● Đã cài 4 )
```

- Colours: Toàn bộ slate, Chưa cài orange, Cần cập nhật blue, Đã cài green.
- Selected: solid fill in that colour, white text and dot. Not selected: light tint, coloured border, coloured text.
- Same selection rules as before (multi-select, "Toàn bộ" exclusive).
- The row status pill "Chưa cài" turns orange to match (Cần cập nhật stays blue, Đã cài green).

### Scan history export (2026-11-16, approved)

- "Xuất CSV": Excel columns Người dùng, Đơn vị, Hãng máy, Số seri máy, MAC card vật lý, Seri ổ cứng (no time column).
- "Xuất theo mẫu": .txt with a header line, then `Người dùng | Đơn vị | Hãng máy | Số seri máy | MAC card vật lý | Seri ổ cứng` per scan.
- A placeholder BIOS serial ("Default string", "To be filled by O.E.M." …) falls back to the mainboard serial.
- History grid gains a "Người dùng" column after "Thời gian".

---

## Addendum 5 (2026-11-16, approved): BitLocker auto-off and Secure Boot gate

Both are admin fleet actions on the organisation's own machines; the app already runs elevated. Both must degrade gracefully per `docs/compatibility.md` (BitLocker absent on Home; Secure Boot absent on legacy BIOS).

### BitLocker auto-off (approved: auto, with an admin on/off box)
- Catalog setting `DisableBitLocker` (default false), toggled in Quản trị → Cấu hình.
- On the "Thông tin máy cài đặt" screen (after login), if enabled, the app turns off BitLocker on every protected fixed drive (begins background decryption) and shows a notice at the bottom, under the unit/rename fields:
  `🔓 BitLocker: đang tắt ổ C:, D: (đang giải mã). Ổ E: đã tắt sẵn.`
- On Windows Home / no BitLocker support: `BitLocker: bản Windows này không hỗ trợ quản lý BitLocker.` and continue.
- `IBitLocker` seam (real impl via WMI `root\cimv2\security\MicrosoftVolumeEncryption`, `Win32_EncryptableVolume` → `DisableKeyProtectors` + `Decrypt`); fake in tests.

### Secure Boot gate (approved: hard block, no skip)
- Catalog setting `SecureBoot` = `(bool Require, string? Message)`; the message is admin-editable and reusable, the check is on/off, both in Quản trị → Cấu hình.
- `ISecureBoot.Enabled`: registry `...\Control\SecureBoot\State\UEFISecureBootEnabled` (1 on / 0 off / missing = null legacy).
- After the scan, if `Require` is on **and** Secure Boot is on, the app shows a block screen instead of the install list — it cannot be skipped:
  ```
  ⚠  Secure Boot đang BẬT — chưa thể cài đặt
  <admin message>
  Hướng dẫn tắt cho máy <hãng>: <phím BIOS + đường dẫn menu>
  [ Khởi động lại máy ]   [ Kiểm tra lại ]   [ Thoát ]
  ```
  - "Khởi động lại máy": `shutdown /r /t 0` (confirm first).
  - "Kiểm tra lại": re-reads the registry (after the user disables it and reboots, the app restarts and re-checks anyway).
  - Secure Boot off or legacy (null): no gate, straight to the install list.
- `SecureBootGuide`: manufacturer (`Win32_ComputerSystem.Manufacturer`) → BIOS key + menu path for Dell, HP, Lenovo, Asus, MSI, Acer; a generic guide otherwise.

---

## Addendum 6 (2026-11-17, approved): unit capitals, inline scripts, toggle switches

### Unit name keeps typed capitals (item 3)
`ComputerName.NormalizeUnit` now only upper-cases the first letter of each word and keeps the rest exactly as typed (after stripping marks/spaces). So `UBND`→`UBND`, `BanQLDA`→`BanQLDA`, `lâm thao`→`LamThao`; typing all-caps keeps all-caps (`LAM THAO`→`LAMTHAO`). The live "Sẽ lưu là: …" preview shows the result.

### Inline pre/post/uninstall scripts (item 1)
Under each script picker, a multiline box to type the `.cmd` content. If the box has text, it is saved as the script (written to a temp `.cmd` and fed as the script file); an empty box falls back to the picked file.

### Toggle switches (item 2, approved scope: options/config only)
A `ToggleSwitch` style (templated CheckBox → slider) replaces the check boxes on **option/config** controls only: Admin (scan options, crack rules, security, per-package "Hiện", "Giữ phiên bản cũ") and the package editor (block_if_* rules, "Chép dữ liệu", require internet, etc.). Row-selection check boxes (pick packages to install, select-all) and the bundle item ticks stay as check boxes.

---

## Addendum 7 (2026-11-18, approved): machine checklist report

> Superseded by Addendum 8b (machine compare against "Dữ liệu tổng"); kept for history.

Admin tab "Danh sách máy": import a CSV of known machines and see which have been scanned.

- Catalog gains `List<string>? KnownMachines` (the imported lines, stored encrypted/shared).
- Import: pick a CSV; each line = one machine, identifiers (serial / physical MAC / disk serial) separated by `;` `,` or `|`; missing fields allowed.
- Match (pure `MachineListReport.Build`): canonicalise ids (uppercase, strip `: - space`) on both sides; a line counts as scanned if any id matches any scan's BIOS/mainboard serial, physical MAC or disk serial. The most recent matching scan gives the hostname, unit and time.
- Report columns: Mã nhận dạng | Trạng thái (Đã quét/Chưa quét) | Tên máy | Đơn vị | Lần quét; counter "Đã quét: X/Y"; "Xuất báo cáo (CSV)".

---

## Addendum 8 (2026-11-18, approved): IPv6 on physical NICs, machine compare, session lock, guest mode, script slots

Every UI part below was approved first as a mockup and then as rendered screenshots before a build.

### 8a. IPv6: also untick the box on physical NICs
`Ipv6Control.Disable()` keeps `Tcpip6\Parameters\DisabledComponents=0xFF` (authoritative, system-wide) and additionally runs
`Get-NetAdapter -Physical | Disable-NetAdapterBinding -ComponentID ms_tcpip6` so the per-adapter "IPv6" box shows unticked.
VPN/virtual adapters are left alone (user's choice). `Ipv6Result.AdaptersUnchecked`; setup-screen notice:
"IPv6: đã tắt và đã bỏ tích IPv6 trên card mạng vật lý (cần khởi động lại máy để có hiệu lực)."

### 8b. "Danh sách máy" = compare scanned machines with "Dữ liệu tổng" (replaces Addendum 7)
- One master list `du-lieu-tong.csv` next to the exe (central when run from the server share) is both the comparison
  reference and a self-growing inventory. Removed `Catalog.KnownMachines`.
- Rows = scanned machines (scan history, newest per machine). Key = the 3 ids only (BIOS serial / physical MAC / disk serial,
  canonicalised); a different unit is the note "Thay đổi đơn vị (kho: …)" on any matched row, never a new machine.
- Status: Có trên hệ thống / Chưa đầy đủ thông tin (missing any of the 3) / Chưa có trong hệ thống.
- Master rules: on-system skipped; incomplete replaces its matched row (old row appended to `danh-sach-bi-xoa.csv`,
  identical re-scans do not churn); unknown added.
- Import: `STT | Đơn vị | Thông tin máy tính` (template `mau-day-du-lieu.xlsx`, saved as CSV), merged into the master.
- Tab columns: STT | Đơn vị | Tên máy | Thông tin máy tính (đang cài) | Trạng thái | Ghi chú; export filters by status/unit;
  CSV: STT | Đơn vị | Tên máy | Thông tin máy (đang cài) | Thông tin máy (trong kho) | Trạng thái | Ghi chú.

### 8c. Session lock: one account on one machine at a time
`SessionLocks` (`<root>\sessions\<hash>.lock`): checked after a correct password; heartbeat every minute; stale after 3 minutes;
the same machine (BIOS serial, else host name) retakes it; released on exit. Login refusal text = `Strings.SessionBusy`.
Admin › Người dùng: columns "Đang mở trên máy" / "Từ lúc", "(máy này)" for the admin's own session, "Gỡ khóa" for others,
note "Phiên tự hết hạn sau 3 phút…". No separate tab (user's choice). Never blocks when the folder cannot be written.

### 8d. Guest mode
Admin › Người dùng switch "Cho phép chế độ khách (không cần đăng nhập)" with the security warning. On: `VaultMeta.GuestWrappedVkB64`
= VK wrapped with a VaultId-derived key (no secret, accepted trade-off). Off: the wrap is deleted. Login shows "hoặc" +
"Vào chế độ khách" only when on. A guest = normal user rights (install/uninstall), never admin, not session-locked, logs as "Khách".

### 8e. Script-only packages and script slots
- A package may be only a script: pick a .ps1/.cmd/.bat as the installer (InstallerType.Script), or leave the installer empty
  and fill exactly one of the pre/post scripts (two scripts and no installer is refused: `PackageEditorViewModel.NoInstaller`).
- Script contents are stored in the catalog (`PackageEntry.Scripts`, filled in `PackageBuilder.ReadManifest`, max 64 KB each).
- Editor: one block per script (trước cài / sau cài / gỡ): title + Chọn file… / Sửa / Xóa, Consolas box below. A slot with
  content is locked (WindowBrush background) until Sửa; editing shows Hủy / Xong with an accent border; Xong with nothing
  typed = Hủy. "Chọn file…" loads the file's content and keeps its extension. Older packages without stored content show a
  note and keep their file. A Script package shows its main script in the post-install slot, where editing replaces it.
- Editing a package now keeps its stored script timeout (was reset to 300).

### 8f. Package presets (samples/demo-scripts)
- TeamViewer "accept exclusively" = `General_DirectLAN=2` + `LanOnly=1` (verified by diffing the registry around the GUI change).
- RustDesk: `rustdesk-clean-local.cmd` pre-script clears `%LocalAppData%\RustDesk` so a reinstall really installs.
- VGCASignService: `vgca-cauhinh.cmd` sets HKCU `VGCA\Sign\USETSA=True`, `TSAADDRESS=http://tsa.ca.gov.vn`,
  `VGCA\CertChecker\ALLOWEDOCSPFORCHECKINGSIGNINGCERT=True`, and registers Active Setup so other Windows accounts get it.

## Addendum 9 (2026-11-19, approved): install order, repair log, unit list, setup screen once

- 9a Install order: `PackageEntry.Order` (Cài đầu tiên / Bình thường / Cài cuối cùng), queue sorted stably by `InstallQueue.Sort`.
- 9b Sổ sửa chữa máy (tile "Sửa chữa", every account except guests), `so-sua-chua.csv` plain CSV:
  - Left, intake: Đơn vị picker with search (unit list, else units in use) → block "Thông tin" (Ngày nhận = today,
    Người tiếp nhận = login account read-only, Người sửa chữa, SĐT, Chú thích) → "Máy tiếp nhận (n)": search box above the
    cards, hits show all 3 ids and "＋ Thêm", "＋ Nhập bằng tay" adds a manual card; each card has its own reason and ✕;
    "Lưu tiếp nhận (n máy)" writes one record per machine.
  - Right, overview: tick column + select-all, STT, Đơn vị, Tên máy, Lý do, Người tiếp nhận, Người sửa, Ngày nhận,
    Thời gian (over 3 days highlighted), Người nhận máy. Bottom bar: Người nhận máy (anyone; one name for every ticked
    machine), Ngày trả, "Hoàn thành", "Sửa" (exactly one), "Xóa" (many, confirmed).
  - "Lịch sử sửa chữa" box next to "Quay lại": STT, search, date/status/unit filters, CSV export of what is shown.
- 9c Unit list: admin tab "Đơn vị" (search, add with "Sẽ lưu là", import template `mau-don-vi.xlsx` saved as CSV, export,
  delete with confirmation, warning for units in Dữ liệu tổng but not in the list). Setup screen: listed unit snaps to the
  list spelling ("✓ có trong danh sách đơn vị"); an unlisted unit shows "Có phải là:" suggestions and blocks non-admins.
- 9d "Thông tin máy cài đặt" shown only on the first login per machine; again only while Secure Boot is required and
  still on, or when the stored unit left the list. No "Đổi đơn vị" button.
- 9e Machine moved to another unit: the newest scan's unit replaces the master's (old row to `danh-sach-bi-xoa.csv`,
  note "Chuyển đơn vị: A → B").

## Addendum 10 (2026-11-29, approved): Release 3.2 — Soft UI

Every screen was rebuilt in "Soft UI" (style 37 of the design study) round by round, each approved from mockups and then from
real screenshots; the user approved the whole release on 2026-11-29. Behaviour is unchanged unless stated.

- 10a Look: palette in `Themes/Theme.xaml` (window `#E8EDF4`, cards `#F5F8FC`, raised white, accent `#3461C9`, soft accent
  `#DCE6FA`; success/warn/danger pairs), Be Vietnam Pro everywhere, app icon C2. Cards (`Raised`) carry their shadow on a
  separate layer so text stays sharp. Lists are "soft rows" (`SoftList` + `TickRow`): column headers in muted 12.5 over
  rows of the same widths, ticked rows lifted onto white, STT and select-all kept. State, source, type and result are
  pills (green ok, amber warning, red error, blue neutral). `ScreenHeading` = plain 24 bold title + subtitle; `SectionBand`
  = 36 px glyph tile + 18 bold title.
- 10b Shell: the side panel replaces the main-screen tiles — machine card, menu (Tổng quan for admins, Cài phần mềm, Báo
  cáo quét, Danh sách máy, Duyệt máy with its badge, Sửa chữa cài đặt, Đổi mật khẩu, Quản trị), account. It rests as a
  76 px icon rail and opens to 252 px over the page on hover (0.12 s) or keyboard focus reached by Tab; it folds 0.25 s
  after the pointer leaves (a clicked item keeps focus but no longer holds it open). Motion 0.22 s, cubic ease-out, off
  when Windows animations are off (`Controls/Motion`). "Cài phần mềm" from Quản trị goes through admin's Back so the list
  is rebuilt from the edited catalog.
- 10c Tổng quan (admins only, their landing page once per login): figures (Dữ liệu tổng, chờ duyệt, đang sửa, phần mềm
  trong kho), machines per unit as columns (8, the rest folded into "Khác"), scanned machines as a ring with % and the
  pending sources in one line, received and returned repairs per week as paired columns (8 weeks from Monday), the
  longest open repairs.
- 10d Folding (`Controls/Reveal`, slide + fade): the repair intake folds to a bar while empty, the install bar appears
  once something is ticked, empty parts show one line ("Không có máy chờ duyệt"…), report tabs that found nothing are
  dimmed, the Tài liệu column only takes room when a package has a guide.
- 10e Screens: Cài phần mềm (greeting, count cards as filters, "Cập nhật tất cả (N)", rows with icon/size/docs); Báo cáo
  quét (Tổng quan tab of six cards, Lịch sử USB its own tab); Danh sách máy and Duyệt máy as mockups 47/48 (Duyệt máy:
  unit editable inline for admins only, a notice for ordinary accounts); Sửa chữa cài đặt stacked — intake on top (phiếu
  as two rows of three fields, machines beside them), overview below with "Nhận từ … đến …" (received date) and one
  action line, "Hoàn thành N máy" asks Người nhận máy + Ngày trả in a small box; the history box condensed to Máy · Lý do
  · Nhận → Trả · Thời gian · Chú thích (CSV unchanged); login panel carries "Copyright © 2026 DungCY@phutho.bca. All
  rights reserved." (one colour, fixed year).
- 10f Quản trị: header holds the open tab's main action; tabs Phần mềm, Bộ cài đặt, Người dùng, Đơn vị, Cấu hình quét,
  Nhật ký, Lịch sử quét. Phần mềm: rows with icon/type/Hiện/Sửa, "Thêm từ thư mục" beside "Thêm phần mềm", "Lấy biểu tượng
  cho N phần mềm" only while some package has none, a ticked bar (Ẩn / Hiện / Xóa N gói; with exactly one ticked,
  "Cập nhật từ thư mục…" + "Giữ bản cũ"). Bộ cài đặt: bundle cards, the form scrolls, software numbered in install order
  with ▲ ▼ ✕ and "+ Thêm phần mềm vào bộ" opening a dialog (icon, id, newest version, kind, size, search, multi-select).
  Người dùng: initials, role pill, live session with Gỡ khóa, two-way role switch. Đơn vị: add/import card, rows with a
  machine-count bar. Nhật ký: Vietnamese action/result pills. Sửa gói: Hủy / Lưu vào kho in the header, cards for
  information, icon and scripts (an empty script is one line "Viết… / Chọn file…"), files, rules.
- 10g Controls: compact calendar for every date field (one month, Monday first, round days, today ringed); pop-up menus
  as white rounded cards; focus rings only for keyboard navigation; dialogs (Dữ liệu tổng, Máy đã xóa, Máy trùng, Chuyển
  sang sửa chữa, Thêm vào hàng đợi, Thêm phần mềm vào bộ) as soft lists.
- 10h Rules: any dialog, Yes/No question, file picker or error box dims the window behind it (`Views/Dim.While`); Esc
  closes the open dialog (or the repair Hoàn thành / history box) and never changes screen.
- 10i Cách khắc phục (approved shots 122/123, 2026-11-29): a failed queue item (not reboot, not a user cancel) opens a
  box over the current screen — never switches screen, also while the queue is minimised — with the plain label and
  explanation, numbered steps, "Còn N phần mềm trong hàng đợi — đóng hộp này để cài tiếp", "Chép chi tiết lỗi" and
  "Đã hiểu, cài tiếp"; the queue waits until it is closed. The failed row shows the label in its pill ("✕ File đang
  mở"), the explanation in red and "Xem cách khắc phục" to reopen the box. Labels and steps come from Core `ErrorHelp`;
  the tray is written "góc dưới cùng bên tay phải (mũi tên ^ lên)".
- 10j (approved shots 150/152, 2026-11-30): Sửa chữa — the intake card no longer folds; it and the overview share the height
  equally; the six shared fields sit on one row and each machine of the intake is one row (machine left, "Lý do sửa chữa"
  right, ✕ at the end). Duyệt máy — a pencil at the end of each pending row (admin only) opens "Sửa thông tin máy chờ
  duyệt" (Đơn vị, Tên máy, Hãng / Model, Seri máy, MAC vật lý, Seri ổ cứng; one identifier required); the edit is stored in
  may-cho-duyet.csv (column "Đã sửa"), the row shows "đã sửa", and approving writes the corrected machine; a scanned row is
  hidden until its next scan.

### Addendum 10k (2026-12-02) — unit filter, repair form, unit chart (approved mockups 201, 202, 203, 205; 206 with the account kept at the bottom)

- **Unit filter first, typed** (`Controls/UnitFilterBox` + `UnitPick`): Danh sách máy, Duyệt máy, Dữ liệu tổng, Máy đã xóa, Sửa chữa overview, Lịch sử sửa chữa. It offers only the units of the list shown, with counts.
- **Repair screen:** the overview fills the screen with a "Thông tin máy tính" column; the intake is one form opened by "+ Tiếp nhận máy" / "Sửa"; the machine added last is on top; Hủy/Esc asks before dropping typed machines. Replaces the always-open intake of 10i.
- **Tổng quan › Máy theo đơn vị:** horizontal bars, every unit (no "Khác"), STT, count, share, search, scroll.
- **Danh sách máy figures:** the number tile grows with the number, "." between thousands.
- **Đổi mật khẩu:** under the account name at the bottom of the side panel, no longer a menu item.
- **Side-panel badges:** "Sửa chữa, cài đặt" shows the machines still being repaired (same pill as Duyệt máy); both badges follow every change at once (the Duyệt máy figure used to wait for a removed "Quay lại").
