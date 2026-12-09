# SecureInstaller Cập nhật (3a) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a separate app on an Internet PC that finds, downloads, checks and exports new versions of watched software to a zip. The admin PC imports that zip, or bare installer files, in one action. Clients follow a per-package update source and an "uninstall below" rule.

**Architecture:**
- **Core** holds what both sides share:
  - the update-bundle format;
  - the Authenticode reader and the MSI UpgradeCode reader;
  - the update-source policy;
  - the importer over `IAdminBackend`, which works with the server and with a folder vault;
  - the client upgrade runner.
- **The new WPF project `src/Installer.Updater`** (`SecureInstaller.CapNhat.exe`) holds the winget client, the watch list, checking, downloading and exporting. Its tests are in `tests/Installer.Updater.Tests`.
- **Quản trị** gets the import button. The package editor gets two fields.

**Tech Stack:** .NET 8 `net8.0-windows`, WPF + CommunityToolkit.Mvvm, xUnit, `Microsoft.Data.Sqlite` (Updater only), YamlDotNet (Updater only, MIT), Windows `wintrust.dll`, `cabinet.dll`, `msi.dll`.

**Spec:** `docs/superpowers/specs/2026-12-08-secureinstaller-capnhat-design.md` (approved 2026-12-08). Read it first. Its "lựa chọn của người thiết kế" lines are requirements.

## Global Constraints

**Platform and build**
- Every Windows 10/11 edition. Self-contained `win-x64`. Never call winget, which LTSC does not have.
- Call dotnet as `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe`. The repo path has a space: quote it.

**Safety**
- Never execute a downloaded installer: in code, in tests, or in the app. Read file bytes or metadata only.
- The Updater holds no vault key, password or vault data. It never talks to the LAN server.
- Signing the catalog happens only through `IAdminBackend` on the admin PC.

**UI rules**
- All UI text is Vietnamese and copied verbatim from the Strings list below.
- Every list has STT plus a select-all box. Secondary buttons are not blue.
- Every dialog or picker goes through `Views.Dim.While`, and Esc closes it.
- Soft UI theme. XAML is written only after the user approves a mockup, and real-screen PNGs are approved before any build.
- A failed download or a refused file names the file and the reason. It never crashes the app.

**Update sources** (`PackageEntry.UpdateSource`): `winget:<id>`, `url:<link>`, `url:<link>#<path inside zip>`, `manual`, `external`, `pinned`. Null means `manual`.

**Commits** end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

**Strings.** Add to `src/Installer.Core/Strings.cs` the ones the Core uses. The user approves the texts before the UI tasks. Values are exact:
- `UpdateLeftover = "Còn sót bản cũ {0} — cần quy tắc gỡ trước cho bản này"`
- `UpdateUninstallOldFailed = "Không gỡ được bản cũ {0} nên chưa cài bản mới"`
- `ImportUpdatesDone = "Đã cập nhật {0} phần mềm"` and the suffixes:
  - `ImportUpdatesNew = ", thêm {0} phần mềm mới (đang ẩn — bật Hiện sau khi cài thử)"`
  - `ImportUpdatesSkipped = ", bỏ qua {0}"`
- Skip reasons, each shown as "<tên> <phiên bản>: <lý do>":
  - `ImportSkipSame = "đã có trong kho"`
  - `ImportSkipOlder = "cũ hơn bản đang có"`
  - `ImportSkipExternal = "phần mềm do hệ thống khác cập nhật hoặc không cập nhật"`
  - `ImportSkipHash = "tệp bị sửa hoặc hỏng (sai mã SHA-256)"`
  - `ImportSkipSigner = "chữ ký không đúng hãng {0}"`
  - `ImportSkipUnsigned = "tệp không có chữ ký số trong khi phần mềm này có chữ ký"`
  - `ImportSkipPinned = "bản đang được bộ phần mềm {0} ghim nên không xóa"` (a note, not a skip)
- `ImportUnverified = "chưa xác minh được hãng"`
- `ImportNotBundle = "Tệp đã chọn không phải gói cập nhật đọc được."`
- `UpdaterNoInstaller = "Không có bộ cài cho toàn máy (chỉ có bản cho từng người dùng hoặc Microsoft Store) — không hỗ trợ."`

## Review Focus

1. **Winget lists the same version but the vendor link already serves a newer build** (SHA drift). The download must be accepted when the signer matches and the file version is not older. It is then exported as that file's version, with the SHA computed locally (Task 4 test `Drifted_hash_with_right_signer_is_taken_with_the_file_version`).
2. **Importing the same zip twice, or an old zip after a newer one,** must change nothing. The report says "đã có trong kho" or "cũ hơn bản đang có" (Task 6 test `Importing_twice_or_an_older_zip_changes_nothing`).
3. **A tampered or re-signed file inside the zip** must be refused, while the other items of that zip still import (Task 6 test `A_tampered_item_is_skipped_and_the_rest_import`).
4. **A package that KSC keeps newer than the vault (source `external`)** must never show "Cần cập nhật" and must never be reinstalled over (Task 1 test `External_package_with_an_older_vault_version_is_not_offered`).
5. **A vendor zip whose chosen installer path tries to escape (zip-slip) or is missing** in a later version must be refused with a message (Task 4 test `Zip_entry_outside_or_missing_is_refused`).

---

## File Structure

**Core (`src/Installer.Core`)**
- `Model/Catalog.cs`: add the `PackageEntry` fields `UpdateSource`, `Signer`, `UpgradeCode`, `UninstallBelow` (all `string? = null`, appended last).
- `Updates/UpdateSources.cs` (new): source kinds and the client policy.
- `Platform/Authenticode.cs` (new): signer reader (`wintrust.dll`).
- `Platform/InstallerInfoReader.cs`: add `ReadUpgradeCode`.
- `Updates/UpdateBundle.cs` (new): the zip format, write and read.
- `Updates/UpdateImporter.cs` (new): import over `IAdminBackend`.
- `Install/UpgradeRunner.cs` (new): uninstall-below and the leftover check around an install.
- `Install/UninstallService.cs`: add `RemoveEntryAsync`.
- `Strings.cs`.

**Updater (`src/Installer.Updater`, new WinExe, AssemblyName `SecureInstaller.CapNhat`)**
- `Winget/WingetIndex.cs`, `Winget/Mszip.cs`, `Winget/WingetManifest.cs`.
- `Watch/WatchItem.cs`, `Watch/WatchStore.cs`, `Watch/Checker.cs`, `Watch/Fetcher.cs`.
- `ViewModels/*`, `Views/*`, `App.xaml`.

**App:** `ViewModels/AdminViewModel*.cs` (import command), a new `ViewModels/ImportMappingViewModel.cs` plus its view, `ViewModels/PackageEditorViewModel.cs` (two fields), `ViewModels/PackageRowViewModel.cs` (policy), `AppServices.cs` (runner wiring).

**Build:** `build/build-capnhat.ps1` (new).

---

### Task 1: Update sources on the package and the client policy

**Files:**
- Modify: `src/Installer.Core/Model/Catalog.cs:12-19` (PackageEntry)
- Create: `src/Installer.Core/Updates/UpdateSources.cs`
- Modify: `src/Installer.App/ViewModels/PackageRowViewModel.cs:87-91`
- Test: `tests/Installer.Core.Tests/Updates/UpdateSourcesTests.cs`, `tests/Installer.App.Tests/PackageListViewModelTests.cs`

**Interfaces:**
- Produces:
  - `PackageEntry(..., string? UpdateSource = null, string? Signer = null, string? UpgradeCode = null, string? UninstallBelow = null)`;
  - `enum UpdateSourceKind { Manual, Winget, Url, External, Pinned }`;
  - `static class UpdateSources`:
    - `const string Manual = "manual", External = "external", Pinned = "pinned";`
    - `string Winget(string id)` → `"winget:" + id`;
    - `string Url(string link, string? zipEntry)` → `"url:" + link (+ "#" + zipEntry)`;
    - `UpdateSourceKind KindOf(string? source)`;
    - `bool Updatable(PackageEntry p)` (false for External/Pinned);
    - `VersionStatus Effective(PackageEntry p, VersionStatus s)`: Older or Newer becomes Equal when `!Updatable(p)`; otherwise unchanged.

- [ ] **Step 1: Write failing tests**

```csharp
[Theory]
[InlineData(null, UpdateSourceKind.Manual)] [InlineData("manual", UpdateSourceKind.Manual)]
[InlineData("winget:Google.Chrome", UpdateSourceKind.Winget)] [InlineData("url:https://x/a.zip#bin/setup.exe", UpdateSourceKind.Url)]
[InlineData("external", UpdateSourceKind.External)] [InlineData("pinned", UpdateSourceKind.Pinned)] [InlineData("rác", UpdateSourceKind.Manual)]
public void Kind_is_read_from_the_source(string? s, UpdateSourceKind k) => Assert.Equal(k, UpdateSources.KindOf(s));

[Fact] public void External_and_pinned_turn_older_and_newer_into_installed()
{
    var p = Pkg() with { UpdateSource = UpdateSources.External };
    Assert.Equal(VersionStatus.Equal, UpdateSources.Effective(p, VersionStatus.Older));
    Assert.Equal(VersionStatus.Equal, UpdateSources.Effective(p, VersionStatus.Newer));
    Assert.Equal(VersionStatus.NotInstalled, UpdateSources.Effective(p, VersionStatus.NotInstalled));
    Assert.Equal(VersionStatus.Older, UpdateSources.Effective(Pkg(), VersionStatus.Older));
}
[Fact] public void Url_keeps_the_zip_entry() => Assert.Equal("url:https://x/a.zip#bin/setup.exe", UpdateSources.Url("https://x/a.zip", "bin/setup.exe"));
```

App test `External_package_with_an_older_vault_version_is_not_offered`: a catalog with one package (`UpdateSource = "external"`, Version 12.5) and an installed app 12.6 matching its detect rule. Assert the row's `Status == VersionStatus.Equal`, `UpdateAllLabel == "Cập nhật tất cả (0)"`, and the row is not installable. A second package, `manual` with an older installed version, still counts: `"Cập nhật tất cả (1)"`.

- [ ] **Step 2: Run the tests, expect a compile failure.** Run: `"$LOCALAPPDATA/Microsoft/dotnet/dotnet.exe" test --filter "UpdateSourcesTests|External_package_with_an_older"`
- [ ] **Step 3: Implement.** Add the fields last in `PackageEntry`, so old catalogs read them as null. Add `UpdateSources`. In `PackageRowViewModel`, set `Status = UpdateSources.Effective(Package, check.Status)`. Repacks and new versions made through `VaultAdmin` and the server backend must carry the four fields the way they carry `Hidden`: grep every `with { Hidden` and every place `Hidden` is copied, and copy the new fields at each of them.
- [ ] **Step 4: Run the tests and the full suite, expect PASS.**
- [ ] **Step 5: Commit:** `feat: per-package update source; external and pinned packages are never offered as updates`

### Task 2: Authenticode signer and MSI UpgradeCode readers

**Files:**
- Create: `src/Installer.Core/Platform/Authenticode.cs`
- Modify: `src/Installer.Core/Platform/InstallerInfoReader.cs`, `MsiNative` (add `MsiOpenDatabaseW`, `MsiDatabaseOpenViewW`, `MsiViewExecute`, `MsiViewFetch`, `MsiRecordGetStringW`)
- Test: `tests/Installer.Core.Tests/Platform/AuthenticodeTests.cs`, `InstallerInfoReaderTests.cs`

**Interfaces:**
- Produces:
  - `sealed record SignerInfo(string Name, bool Valid)`. `Name` = `"CN=<cn>, O=<o>"` taken from the leaf certificate subject, keeping only the CN and O parts, in that order; O is omitted when absent.
  - `static class Authenticode { SignerInfo? Read(string path); }`. It returns null when the file has no embedded signature or cannot be read. `Valid` = `WinVerifyTrust(WINTRUST_ACTION_GENERIC_VERIFY_V2)` returns 0 with `WTD_REVOKE_NONE` and `WTD_CACHE_ONLY_URL_RETRIEVAL`, so the check never goes to the network. It never throws.
  - `InstallerInfoReader.ReadUpgradeCode(string msiPath) -> string?`: `SELECT Value FROM Property WHERE Property='UpgradeCode'` through `MsiOpenDatabaseW(path, MSIDBOPEN_READONLY)`. Returns null on any failure.

- [ ] **Step 1: Write failing tests**
  - `Signed_runtime_file_reads_Microsoft_and_is_valid`: path = `typeof(object).Assembly.Location`. Assert `Name` contains `"O=Microsoft Corporation"` and `Valid`.
  - `A_flipped_byte_keeps_the_name_but_is_not_valid`: copy that file to a temp folder, flip one byte at offset 0x400, assert `Valid == false`.
  - `Unsigned_file_reads_null`: a temp text file.
  - `Missing_file_reads_null`.
  - `UpgradeCode_is_read_from_a_minimal_msi`: a test helper `TestMsi.Create(path, upgradeCode)` creates the database with `MsiOpenDatabaseW(path, MSIDBOPEN_CREATE)`, runs `CREATE TABLE Property (Property CHAR(72) NOT NULL, Value CHAR(0) NOT NULL LOCALIZABLE PRIMARY KEY Property)`, inserts `UpgradeCode`, and commits. Assert `"{C1DFDF69-5945-32F2-A35E-EE94C99C7CF4}"`.
  - `UpgradeCode_of_a_broken_file_is_null`: the existing `hỏng.msi` case.
- [ ] **Step 2: Run, expect FAIL.** Run: `"$LOCALAPPDATA/Microsoft/dotnet/dotnet.exe" test tests/Installer.Core.Tests --filter "AuthenticodeTests|UpgradeCode"`
- [ ] **Step 3: Implement** the P/Invoke. Read the subject with `X509Certificate.CreateFromSignedFile`, then `X509Certificate2.GetNameInfo` / `SubjectName` parsing for CN and O.
- [ ] **Step 4: Run, expect PASS.**
- [ ] **Step 5: Commit:** `feat(core): Authenticode signer reader and MSI UpgradeCode reader`

### Task 3: The update-bundle format

**Files:**
- Create: `src/Installer.Core/Updates/UpdateBundle.cs`
- Test: `tests/Installer.Core.Tests/Updates/UpdateBundleTests.cs`

**Interfaces:**
- Produces:
  - `sealed record UpdateItem(string Key, string Source, string Name, string? Publisher, string Version, string File, string Sha256, string? Signer, bool Unsigned, string Kind, string? ProductCode, string? UpgradeCode, string? DisplayVersion)`. It is not called `BundleItem`, because `Model.BundleItem` already exists.
  - `sealed record UpdateManifest(int Format, DateTimeOffset Created, List<UpdateItem> Items)`. `Format` = 1.
  - `static class UpdateBundle`:
    - `const string ManifestName = "capnhat.json", FilesDir = "files";`
    - `string Write(string folder, DateTimeOffset now, IReadOnlyList<(UpdateItem Item, string Path)> items)`: writes `CapNhat-yyyyMMdd-HHmm.zip` with `CompressionLevel.NoCompression`, streaming each file. If the name exists, adds `-2`, `-3`, and so on, so it never overwrites. Returns the full path.
    - `UpdateManifest Read(string zip, string extractDir)`: refuses with `UserMessageException(Strings.ImportNotBundle)` when the zip is not readable, has no `capnhat.json`, has `Format != 1`, or an item `File` is not a bare file name (no `/`, `\`, `..`, `:`). Extracts only `files/<File>` of the listed items into `extractDir`.

- [ ] **Step 1: Write failing tests**
  - `Write_then_Read_round_trips_items_and_bytes`: two items with a Vietnamese name `"Bộ gõ"`. Assert the manifest is equal and the extracted bytes are equal.
  - `Write_never_overwrites_an_existing_zip`: two writes at the same minute give two paths.
  - `Read_refuses_a_non_bundle_and_a_traversing_file_name`: a plain zip without a manifest, and an item with `File = "..\\x.exe"`. Both throw with the message `Strings.ImportNotBundle`.
  - `Unlisted_entries_are_not_extracted`: a zip with an extra `files/evil.exe` not in the manifest. Assert it is absent from `extractDir`.
- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement.** Use the System.Text.Json options of `Model.Json`.
- [ ] **Step 4: Run, expect PASS.**
- [ ] **Step 5: Commit:** `feat(core): update bundle format (capnhat.json + files)`

### Task 4: Updater project with winget index, watch list, checking and fetching

**Files:**
- Create: `src/Installer.Updater/Installer.Updater.csproj`:
  - WinExe, `net8.0-windows`, UseWPF, AssemblyName `SecureInstaller.CapNhat`;
  - references Core and `src/Installer.App` (for the theme, see Task 8);
  - packages `Microsoft.Data.Sqlite` 8.0.* and `YamlDotNet`;
  - `InternalsVisibleTo Installer.Updater.Tests`;
  - an `app.manifest` with `asInvoker` (no admin rights needed).
- Create: `Winget/Mszip.cs`, `Winget/WingetIndex.cs`, `Winget/WingetManifest.cs`, `Watch/WatchItem.cs`, `Watch/WatchStore.cs`, `Watch/Checker.cs`, `Watch/Fetcher.cs`.
- Create: `tests/Installer.Updater.Tests` (xUnit, same settings as the other test projects). Add both projects to `SecureInstaller.sln`.

**Interfaces:**
- Consumes: `Authenticode.Read`, `InstallerInfoReader.Read` / `ReadUpgradeCode`, `InstallerKindDetector.Detect`, `UpdateItem`.
- Produces:
  - `static class Mszip { byte[] Decompress(byte[] data); byte[] Compress(byte[] data); }`. Uses `cabinet.dll`, algorithm 2. `Compress` exists for tests.
  - `sealed class WingetIndex`:
    - `static Task<WingetIndex> LoadAsync(HttpClient http, string cacheDir, CancellationToken ct)`. Downloads `https://cdn.winget.microsoft.com/cache/source2.msix` into `cacheDir`, using If-None-Match / If-Modified-Since. If the download fails but a cached copy exists, it uses the cached copy. It extracts `Public/index.db`.
    - `IReadOnlyList<WingetHit> Search(string text, int max = 50)`.
    - `Task<IReadOnlyList<WingetVersion>> VersionsAsync(string id, CancellationToken ct)`.
    - `Task<WingetManifest> ManifestAsync(WingetVersion v, CancellationToken ct)`. Throws `InvalidDataException` when the manifest's SHA-256 is not `v.Sha256`.
    - Records: `WingetHit(string Id, string Name, string? Publisher, string LatestVersion)`, `WingetVersion(string Id, string Version, string RelativePath, string Sha256)`.
  - `sealed record WingetManifest(string Id, string Version, string? Publisher, string? DefaultType, string? UpgradeCode, string? DisplayVersion, List<WingetInstaller> Installers)`. `WingetInstaller(string Architecture, string Url, string Sha256, string? Type, string? Scope, string? ProductCode)`. `static WingetInstaller? Pick(WingetManifest m)` applies the spec §5.1 order:
    - architecture x64 > x86 > neutral;
    - scope machine or none, never user;
    - type msi/wix > inno > nullsoft > burn > exe > zip/portable;
    - msix/appx/pwa excluded.
  - `sealed record WatchItem(string Key, string Source, string Name, string? Signer, bool Unsigned, string? LastVersion, string? LastSha256, string? LastFile, string? LastExportedVersion, string? ETag, string? LastModified, long? Length)`. `WatchStore` reads and writes `theo-doi.json` next to the exe, atomically (write a temp file, then replace).
  - `sealed class Fetcher(HttpClient http, string downloadDir)`:
    - `Task<FetchResult> FetchAsync(WatchItem w, CancellationToken ct)`;
    - `sealed record FetchResult(WatchItem Updated, UpdateItem? Item, string? FilePath, string? Problem)`.
    - Downloads to `.part` files and resumes with Range (`ResumableDownload` when the SHA is known).
    - For `url:...#entry`, opens the zip, refuses entries escaping the zip root or missing, and extracts only that entry.
    - Verifies: SHA (winget); the signer equals `w.Signer` unless `w.Unsigned`; an unsigned file for a signed item is refused.
    - Drift rule from spec §5.1: when the winget SHA differs, accept only if the signer matches and the file version is not lower than the winget version. The file version is used, and the SHA is computed locally.
    - `Problem` is a Vietnamese sentence naming the file. It never throws, except on cancellation.
  - `sealed class Checker(HttpClient http, WingetIndex? index)`: `Task<string?> NewerVersionAsync(WatchItem w, CancellationToken ct)`.
    - winget: compares `latest_version` with `w.LastVersion` using `VersionComparer`.
    - url: HEAD request. ETag, Last-Modified or Length changed, or none of them present, returns `"?"`, meaning "tải để biết".
    - manual: null.

- [ ] **Step 1: Write failing tests.** All tests use a fake `HttpMessageHandler`. Fixtures:
  - an `index.db` built by the test with the `packages`, `norm_publishers2` and `norm_names2` schema of spec §4;
  - `versionData.mszyml` made with `Mszip.Compress`;
  - a manifest YAML, the Chrome sample from the spec.

  Tests:
  - `Search_finds_by_name_id_and_moniker` (Google.Chrome found by "chrome").
  - `Versions_url_uses_the_first_8_hex_of_the_hash`.
  - `Manifest_with_a_wrong_sha_is_refused`.
  - `Pick_prefers_x64_machine_msi_and_skips_user_scope_and_msix`.
  - `Pick_returns_null_when_only_user_or_store_installers`.
  - `Unchanged_index_is_not_downloaded_again` (the handler returns 304).
  - `Cached_index_is_used_when_offline`.
  - `Drifted_hash_with_right_signer_is_taken_with_the_file_version`. Use a signed file copied from `typeof(object).Assembly.Location` as the "installer", and give the watch item that file's signer.
  - `Wrong_signer_is_refused_and_named`.
  - `Unsigned_file_for_a_signed_item_is_refused`.
  - `Zip_entry_outside_or_missing_is_refused`.
  - `Interrupted_download_resumes_with_range`.
  - `WatchStore_round_trips_and_survives_a_crash_mid_write` (a leftover temp file is ignored).
- [ ] **Step 2: Run, expect FAIL.** Run: `"$LOCALAPPDATA/Microsoft/dotnet/dotnet.exe" test tests/Installer.Updater.Tests`
- [ ] **Step 3: Implement.** Searching: `packages.name`/`id`/`moniker` LIKE, plus `norm_names2`; publisher from `norm_publishers2`; escape `%` and `_`. Keep the HTTP base URL as one constant.
- [ ] **Step 4: Run Updater tests and the full suite, expect PASS.**
- [ ] **Step 5: Commit:** `feat(updater): winget index, watch list, checking and verified fetching`

### Task 5: Import on the admin PC

**Files:**
- Create: `src/Installer.Core/Updates/UpdateImporter.cs`
- Test: `tests/Installer.Core.Tests/Updates/UpdateImporterTests.cs`, using a real folder vault (`NewVault()` pattern of `InstallServiceTests`) through `FolderAdminBackend`.

**Interfaces:**
- Consumes: `IAdminBackend` (`Catalog`, `AddPackage`, `UpdatePackageFilesAsync`, `UpdatePackageInfo`, `RemovePackage`), `UpdateBundle.Read`, `Authenticode.Read`, `InstallerInfoReader`, `InstallerKindDetector`, `PackageSource.Create`, `UpdateSources`.
- Produces:
  - `sealed record Unmapped(UpdateItem Item, string? SuggestedPackageId)`.
  - `sealed record ImportReport(int Updated, int Added, List<string> Skipped, List<string> Notes, List<string> Unverified)`, plus `string Summary()` built from the Strings of the Global Constraints.
  - `sealed class UpdateImporter(IAdminBackend admin, Func<TempWorkspace> workspace)`:
    - `Task<ImportReport> ImportZipAsync(string zip, Func<IReadOnlyList<Unmapped>, IReadOnlyDictionary<string, string?>> map, CancellationToken ct)`;
    - `Task<ImportReport> ImportFilesAsync(IReadOnlyList<string> installers, Func<...> map, CancellationToken ct)`: bare files become items with Source `manual`, a key = file name, and version, signer and codes read from the file.
    - `map` is called **once** with every item that has no package whose `UpdateSource` equals the item's Source. It returns item Key → package id, or null for "Tạo gói mới".
    - `static string Slug(string name)`: moved from `PackageEditorViewModel.Slug`, and the editor calls it.
    - `static string AutoRegex(string name)`: moved from `PackageEditorViewModel.AutoRegex`.
- Rules, in this order per item (spec §5.2/5.3):
  1. SHA mismatch: skip with `ImportSkipHash`.
  2. Signature check:
     - signed but invalid, or the signer differs from the item's signer: skip with `ImportSkipSigner`;
     - the package has a `Signer` and the item's signer differs: skip with `ImportSkipSigner`;
     - the package has a `Signer` and the item is unsigned: skip with `ImportSkipUnsigned`;
     - unsigned and accepted (the package has no Signer): add to `Unverified`.
  3. The target package is `external` or `pinned`: skip with `ImportSkipExternal`.
  4. Version = spec order: `DisplayVersion` → MSI `ProductVersion` → item Version → exe product version. Equal to an existing version: skip with `ImportSkipSame`. Lower than the newest: skip with `ImportSkipOlder`.
  5. Existing package: `UpdatePackageFilesAsync` from the newest version, with only the installer replaced and `keepOld: true`. Then `UpdatePackageInfo` sets Version, `UpdateSource` (when it was manual/null and the item's source is not manual), `Signer` (first time: the item's), `UpgradeCode`, `Detect.ProductCode` (MSI), and `UninstallBelow`. `UninstallBelow` = the new version when both the old and the new package have an UpgradeCode and they differ; otherwise it keeps the previous value.
  6. New package: id = `Slug(Name)` (with `-2` and so on when taken), detect = `AutoRegex(Name)` plus the ProductCode, kind and args from `InstallerKindDetector`, **`Hidden = true`**, and the source, signer and codes.
  7. Pruning: delete versions older than the previous one, except a version that a bundle pins (`Bundle.Items[].Version`). Those go to `Notes` with `ImportSkipPinned`.

- [ ] **Step 1: Write failing tests.** As the installer use a tiny script package or a copied signed file. Tests:
  - `New_version_inherits_settings_and_keeps_one_previous` (scripts, Hidden, ForUnit, Order, Data kept; three versions become two).
  - `First_import_asks_once_and_remembers_the_source` (the map is called once for two unmapped items; the second import does not call it).
  - `New_package_starts_hidden_and_is_counted_as_added`.
  - `Importing_twice_or_an_older_zip_changes_nothing`.
  - `A_tampered_item_is_skipped_and_the_rest_import`.
  - `Signer_change_is_refused_and_unsigned_on_a_signed_package_is_refused`.
  - `External_package_is_skipped`.
  - `Changed_upgrade_code_sets_uninstall_below`.
  - `Bundle_pinned_version_is_not_deleted_and_noted`.
  - `Bare_files_import_like_a_zip`.
  - `Summary_text_matches_the_strings` (exact text for 2 updated, 1 new, 1 skipped).
- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement.** No UI types in Core.
- [ ] **Step 4: Run, expect PASS. Run the full suite** (the editor still passes after moving `Slug`/`AutoRegex`).
- [ ] **Step 5: Commit:** `feat(core): import update bundles and installer files into the vault`

### Task 6: Client upgrade runner (uninstall below, leftover check)

**Files:**
- Create: `src/Installer.Core/Install/UpgradeRunner.cs`
- Modify: `src/Installer.Core/Install/UninstallService.cs` (add `RemoveEntryAsync`), `src/Installer.App/AppServices.cs:516-533` (wrap the install delegate)
- Test: `tests/Installer.Core.Tests/Install/UpgradeRunnerTests.cs`

**Interfaces:**
- Produces:
  - `UninstallService.Task<InstallOutcome> RemoveEntryAsync(PackageEntry pkg, InstalledApp row, string username, HardwareInfo hw, IProgress<InstallProgress> progress, CancellationToken ct)`. It removes exactly that visible HKLM row through the existing BCU path (`BcuPlan(row)`); success means the key disappeared.
  - `sealed class UpgradeRunner(Func<PackageEntry, IReadOnlyList<InstalledApp>> find, Func<PackageEntry, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> install, Func<PackageEntry, InstalledApp, IProgress<InstallProgress>, CancellationToken, Task<InstallOutcome>> remove, Action<PackageEntry, string> note)`, with `Task<InstallOutcome> RunAsync(PackageEntry pkg, IReadOnlyList<PackageEntry> catalog, IProgress<InstallProgress> progress, CancellationToken ct)`.
    - **Old rows:** the union of `find(p)` over every catalog entry with the same Id (old versions included), visible (`!SystemComponent`), deduplicated by KeyName and Is64Bit.
    - **Before installing:** when `pkg.UninstallBelow` is set, remove each old row whose `DisplayVersion` compares lower than it. Any failure returns `Failed` with `string.Format(Strings.UpdateUninstallOldFailed, row.DisplayVersion)` and does not install.
    - **After a Success/RebootRequired install:** any old row whose DisplayVersion is not Equal to `pkg.Version` calls `note(pkg, string.Format(Strings.UpdateLeftover, v))`. The runner never removes it.
  - In AppServices, `note` writes a log entry with action `"update-check"` through the session's existing log writer.

- [ ] **Step 1: Write failing tests** with fake delegates:
  - `Without_rule_installs_in_place_and_removes_nothing`.
  - `Rule_removes_only_older_rows_then_installs`.
  - `Failed_removal_stops_before_install_with_the_message`.
  - `Old_rows_found_through_previous_versions_even_when_renamed` (an old version with another detect regex).
  - `Leftover_after_install_is_noted_not_removed`.
  - `System_component_rows_are_ignored`.
- [ ] **Step 2: Run, expect FAIL.**
- [ ] **Step 3: Implement and wire.** In AppServices, the `PackageListViewModel` install delegate becomes `(pkg, progress, ct) => runner.RunAsync(pkg, session.Catalog.Packages, progress, ct)`.
- [ ] **Step 4: Run, expect PASS. Run the full suite.**
- [ ] **Step 5: Commit:** `feat: uninstall-below rule and leftover check around updates`

### Task 7: Admin UI: import button, mapping dialog, editor fields (mockup first)

**Gate:** the controller shows mockups first and waits for the user's approval:
- the Quản trị › Phần mềm button "Nhập gói cập nhật…" (one file picker that accepts `.zip;.exe;.msi`, several files allowed);
- the mapping dialog: STT, select-all, item name, version, signer, a package picker with "Tạo gói mới", OK/Hủy;
- the report line;
- the editor fields "Nguồn cập nhật" and "Gỡ bản cũ khi máy có bản thấp hơn".

The design is recorded in this plan after approval.

**Approved design (user, 2026-12-09):**
- Phần mềm tab toolbar: a new `SecondaryButton` "Nhập gói cập nhật…" (glyph `&#xE896;`) right after "Cập nhật từ thư mục…". One file picker (`*.zip;*.exe;*.msi`, Multiselect). A picked zip goes to `ImportZipAsync`; installer files go to `ImportFilesAsync`; files auto-map silently when recognised.
- Mapping dialog "Ghép tệp với phần mềm" (in `DialogWindow`, dims behind) only for items not auto-mapped. Subtitle "Các tệp dưới đây chưa tự nhận ra. Chọn phần mềm trong kho cho từng tệp." Columns: select-all box, STT, Tệp, Phiên bản, Hãng ký số, Phần mềm (combo of vault packages plus "Tạo gói mới"). Defaults: ticked, the suggestion else "Tạo gói mới" (new packages are always hidden). An unticked row is skipped. An unsigned file shows `Strings.ImportUnverified` in orange in Hãng ký số. Buttons Hủy (secondary) / Nhập (primary), equal width.
- Report: the admin status line shows `ImportReport.Summary()`; when Notes or Unverified are non-empty a second line "Lưu ý: " + items joined by "; " (unverified items as "<name> <version> — chưa xác minh được hãng").
- Editor, section Thông tin phần mềm, right under "Tên phần mềm trên máy": label "Nguồn cập nhật", combo "Tải tay" / "Do hệ thống khác cập nhật" / "Không cập nhật"; a `winget:`/`url:` source replaces the combo with read-only text "Danh mục winget: <id>" / "Link hãng: <link>". Then a ToggleSwitch "Gỡ bản cũ khi máy có bản thấp hơn" with a version TextBox on its right (enabled only when on; saved to `UninstallBelow`, null when off or blank), and a Muted hint: "Chỉ bật cho phần mềm không cài đè được lên bản cũ. Chương trình chỉ gỡ đúng bản của phần mềm này mà máy đang có, thấp hơn số phiên bản ghi ở ô bên phải. Nếu gỡ không được thì không cài bản mới."
- Strings approved: `ImportSkipNoVersion = "không đọc được phiên bản trong tệp"`, `ImportSkipUnmapped = "chưa ghép gói"`.

**Files:**
- Modify: `src/Installer.App/ViewModels/AdminViewModel*.cs`, `PackageEditorViewModel.cs`, the matching views.
- Create: `src/Installer.App/ViewModels/ImportMappingViewModel.cs` and its view in `DialogWindow`.
- Test: `tests/Installer.App.Tests/AdminViewModelTests.cs`, `PackageEditorViewModelTests.cs`

**Interfaces:**
- Consumes: `UpdateImporter`, `ImportReport.Summary()`, `UpdateSources`.
- Produces: `AdminViewModel.ImportUpdatesCommand`.
  - Picking a zip calls `ImportZipAsync`; picking installer files calls `ImportFilesAsync`.
  - It runs through the existing `Run` and status pattern, with busy state and dimming.
  - The editor's "Nguồn cập nhật" offers exactly: "Tải tay" (`manual`), "Do hệ thống khác cập nhật" (`external`), "Không cập nhật" (`pinned`). A `winget:`/`url:` source shows as read-only text: "Danh mục winget: <id>" or "Link hãng: <link>".

- [ ] **Step 1: Write failing tests**
  - `Import_runs_the_importer_and_shows_the_summary` (fake importer).
  - `Mapping_dialog_defaults_to_the_suggestion_and_new_package`.
  - `Editor_saves_external_source_and_uninstall_below`.
  - `Editor_shows_winget_source_read_only`.
- [ ] **Step 2: Run, expect FAIL.** **Step 3: Implement** per the approved mockups. **Step 4: Run, expect PASS.**
- [ ] **Step 5: Render the screens to PNGs** in `D:\SecureInstaller-3.1-anh-duyet\<dd-MM>\` for the user.
- [ ] **Step 6: Commit:** `feat(app): import updates from Quản trị; update source in the package editor`

### Task 8: Updater UI and build script (mockup first)

**Gate:** the controller shows mockups first and waits for approval:
- the main window: list with STT, select-all, Tên, Nguồn, Bản đã tải, Bản mới, Trạng thái; buttons Thêm phần mềm…, Thêm tệp…, Kiểm tra bản mới, Tải về, Xuất ra thư mục…;
- the add dialog: search box, results, the "dán link" box, the zip-entry picker, and the signer confirmation "Hãng ký: …" or "không có chữ ký";
- the export result.

**Approved design (user, 2026-12-09):**
- Main window (Soft UI, Theme.xaml): `ScreenHeading` "Theo dõi phần mềm", subtitle "Tìm bản mới, tải về rồi xuất ra thư mục để chép sang máy chủ."; a status line (e.g. "Đã kiểm tra lúc HH:mm · N phần mềm có bản mới"). Top-right: "+ Thêm phần mềm…" and "Thêm tệp…" (secondary). SoftList columns: select-all, STT, Tên, Nguồn ("winget: <id>" / "Link hãng" / "Tải tay"), Bản đã tải, Bản mới ("—" when none), Trạng thái pill, "Xuất lại" checkbox. Pills: "Có bản mới", "Đang tải {n}%", "Đã tải, chưa xuất", "Đã xuất", `Strings.ImportUnverified` (orange), "Lỗi: <message>" (red). Bottom: "Xóa khỏi danh sách" (secondary, left; asks first, through Dim.While), then "Kiểm tra bản mới", "Tải về ({n})" (secondary), "Xuất ra thư mục…" (the only primary button). Drag-drop of .exe/.msi onto the window = "Thêm tệp…".
- Add dialog "Thêm phần mềm": "Gõ tên phần mềm (tìm trong danh mục winget)" + box + "Tìm"; result rows as radio choices (name, publisher, version, winget id); "─── hoặc ───"; "Không có trong danh mục? Dán link tải của hãng:" + URL box; when the link is a zip, "Nếu link là tệp .zip: chọn bộ cài bên trong" + combo of .exe/.msi entries. After a choice the installer is fetched (never run) and "Hãng ký số: <signer> ✓" shown, or in orange "Tệp không có chữ ký số — chưa xác minh được hãng. Vẫn thêm?"; no machine-wide installer → red `Strings.UpdaterNoInstaller` and Thêm disabled. Hủy / Thêm equal width. Thêm = the admin confirmed the signer (saved as Signer, or Unsigned=true).
- Export result in the status line: "Đã xuất {n} phần mềm vào {path}" + a "Mở thư mục" link button.

**Files:**
- Create: `src/Installer.Updater/App.xaml(.cs)`, `ViewModels/MainViewModel.cs`, `ViewModels/AddWatchViewModel.cs`, `Views/*`, `build/build-capnhat.ps1`.
- Test: `tests/Installer.Updater.Tests/MainViewModelTests.cs`

**Interfaces:**
- Consumes: Task 4 types and `UpdateBundle.Write`.
- Theme: merge `pack://application:,,,/SecureInstaller;component/Themes/Theme.xaml` (the Updater references `Installer.App`). Add `// shortcut: references the whole client assembly for its theme; move Themes/Controls to a shared library when a third app needs them`.
- Behaviour:
  - "Xuất ra thư mục…" writes only items whose downloaded version is not yet exported, unless the row's "Xuất lại" box is ticked.
  - After export, `LastExportedVersion` is saved.
  - The status line reads `"Đã xuất {n} phần mềm vào {path}"`.
  - An add whose winget package has no usable installer shows `Strings.UpdaterNoInstaller`.
  - "Thêm tệp…" (source 3) copies the picked or dropped `.exe`/`.msi` into `tai-ve\`. It reads name, version, signer and codes, then creates or refreshes a `manual` WatchItem whose `LastVersion`/`LastFile` point at the file. The item is exported like any downloaded item. Check and download skip manual items.
- `build/build-capnhat.ps1 -Out <dir> [-Version x.y.z]` publishes `src/Installer.Updater` self-contained `win-x64` into `<dir>\SecureInstallerCapNhat\`. Pick dotnet the same way as `build-portable.ps1`.

- [ ] **Step 1: Write failing tests**
  - `Add_from_search_confirms_signer_and_saves_the_item`.
  - `Add_shows_unsupported_when_no_machine_installer`.
  - `Export_writes_only_new_versions_and_remembers_them`.
  - `Check_marks_rows_with_newer_versions`.
- [ ] **Step 2: Run, expect FAIL.** **Step 3: Implement** per the approved mockups. **Step 4: Run, expect PASS. Run the full suite.**
- [ ] **Step 5: Live check on this PC**, which has Internet: add "Google Chrome", check, download and export. Confirm the zip holds `googlechromestandaloneenterprise64.msi` with signer `CN=Google LLC, O=Google LLC`. Never run the MSI.
- [ ] **Step 6: Render PNGs for approval. Commit:** `feat(updater): SecureInstaller Cập nhật app and build script`

### Task 9 (addendum, user-approved 2026-12-09): "Đổi hãng ký…" in the package editor

Why: a vendor's signer can legitimately change (company rename); without this every later import is refused forever.

**Approved design:**
- Editor, group "Nguồn cập nhật": a line "Hãng ký số: <Signer>" (or "Hãng ký số: " + `Strings.ImportUnverified` when Unsigned / none) with a SecondaryButton "Đổi hãng ký…" on the right (admin only).
- Dialog "Đổi hãng ký số" (DialogWindow, dims behind, Esc closes): text "Chọn một tệp cài của hãng (bản mới) để lấy hãng ký từ chính tệp đó."; a read-only path box + "Chọn tệp…" (`*.exe;*.msi`, through Dim.While); "Hãng ký hiện tại: <old or chưa xác minh được hãng>"; "Hãng ký mới: <signer>  ✓ chữ ký hợp lệ" read with `Authenticode.Read` from the picked file (never executed, never added to the vault); a file without a valid signature shows red "Tệp này không có chữ ký số hợp lệ — không dùng để đổi hãng được."; checkbox "Tôi đã kiểm tra hãng ký mới là đúng hãng của phần mềm này"; Hủy / Đổi equal width, Đổi enabled only with a valid signer, a signer different from the current one, and the box ticked.
- Đổi saves `Signer = new`, `Unsigned = false` on the package (every version of the same Id, so the importer's newest-version check uses it) through the existing VaultAdmin save path (catalog-changed-elsewhere refusal kept), and writes a log entry action "signer-change", detail "Đổi hãng ký: <old> → <new>".
- Tests: dialog refuses unsigned/invalid and same signer; Đổi persists Signer/Unsigned on all versions and logs; a subsequent import with the new signer is accepted and with the old one refused.
