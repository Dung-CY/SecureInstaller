# SecureInstaller Server — Plan 2c: Admin over the server — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An Admin account in server mode runs Quản trị from its own PC: software, bundles, units, scan settings, users with the four roles, sessions, Nhật ký, Lịch sử quét, and the machine screens with the admin key. Two things it cannot do today get fixed first: unreachable-server saves freezing the window, and two admins overwriting each other's Dữ liệu tổng.

**Architecture:**
- **Signing key custody.** The signing key stays on admin PCs. The server stores each admin's copy wrapped with Argon2id(that admin's password) and hands it back after login, where the app unwraps it. Admin status = being able to unwrap it, as in folder mode.
- **One backend seam for Quản trị.** `AdminViewModel` (today bound to `VaultSession`) moves onto one interface, `IAdminBackend`, the same way 2b moved the machine screens onto `IMachineData`.
  - `FolderAdminBackend` wraps today's `VaultSession` / `VaultAdmin` / `SessionLocks` / `EncryptedLog` unchanged.
  - `ServerAdminBackend` publishes through the server: it signs the catalog header locally, uploads new blobs/docs/DuLieu, and calls the account, session and log endpoints.
- **The UI changes** are the "Cán bộ đơn vị / Khách" columns of Phần mềm (approved shot 140) and the server variant of Người dùng: four roles, unit, bulk unit accounts.

**Tech Stack:** as Plans 2a/2b.

**Spec:** `docs/superpowers/specs/2026-11-29-secureinstaller-server-design.md` (§5.3–5.4 keys and catalog, §6 roles, §7 UI items 3–4). It builds on Plans 2a/2b (`docs/superpowers/plans/2026-11-29-secureinstaller-server-2a-foundation.md`, `docs/superpowers/plans/2026-11-30-secureinstaller-server-2b-shared-data.md`). The must-do items come from `docs/superpowers/backlog-server-2b.md`. Branch: `feat/server-2a`.

## Amendment 2026-11-30 (user: "a chỉ để một admin thôi") — overrides the text below

- **Exactly one Admin account.** The server refuses to create or promote a second Admin (400). Quản trị › Người dùng offers only Cán bộ trung tâm / Cán bộ đơn vị.
- **Dropped:** creating admins, demoting or deleting the admin, resetting another admin's password and wrapping the key for a new admin.
- **Signing key wraps:** made only by `VaultPush` and by the admin changing its own password.
- **Optimistic check on Dữ liệu tổng dropped.** The session lock already prevents two admin sessions at once, so it goes:
  - from Global Constraints;
  - from Review Focus 1;
  - from Task 1 (`MasterSave`/409);
  - from Task 2 (`BasedOnSavedAt`, `MasterChangedException`, `Strings.MasterChanged`);
  - from Task 5 (conflict handling and its test).
- **Tests and test names drop accordingly:**
  - `Demoting_an_admin_drops_its_key_and_ends_its_sessions` → `A_second_admin_is_refused`.
  - `New_admin_created_by_an_admin_can_unwrap_the_key_and_publish` is removed.
  - `Concurrent_approvals_second_gets_master_changed_and_keeps_its_pending_rows` is removed.
- **Task 5 still keeps:** async server commands, the safe write orders and their tests.

## Scope decisions (made while planning)

- **Moved to 2d:** "app-version upload" and "server.json editing". Both exist only to feed the client self-update and anti-rollback of 2d.
- **Bulk unit accounts:** ONE shared initial password typed by the admin, changed at first login (user decision 2026-11-30, re-confirmed). Do not add random passwords.
- **Server admin without a key:** the setup admin has no key until the first `push-server`. `VaultPush` then uploads the signing key wrapped with the server admin's password. Until a key exists, an admin login still lands on the 2a notice page.
- **Folder (portable) mode:** keeps every behaviour and every existing test unchanged.

## Global Constraints

- Everything in the Global Constraints of Plans 2a and 2b still holds: roles, visibility, sessions, pinning, the server role table, Vietnamese strings, mockup + .png approval before XAML, portable mode unchanged, `Dự án 1` test paths, `ConfigureAwait(false)`, commit trailer.
- **The server never sees the signing key in clear.** It stores `wrapped_signing_key` + `signing_salt` per Admin account (columns from 2a). Wrapping = `KeyWrap.Wrap(key, KeyDerivation.DeriveKek(password, salt))`, the same as `VaultStore`.
  - Created by: `VaultPush`, an admin creating an admin, an admin resetting another admin's password, an admin changing its own password.
  - A role change away from Admin deletes it.
- **Account rules** (server-side, tested):
  - no self-demotion and at least one Admin (2a rule, kept);
  - a Cán bộ đơn vị account needs a unit from `Catalog.Units`;
  - a reset password sets must_change = true;
  - bulk "Tạo tài khoản cho các đơn vị" creates `Unit` accounts named exactly after each listed unit that has no account yet, all with the one typed password and must_change = true.
- **Dữ liệu tổng optimistic check:**
  - `PUT /api/master` carries `BasedOnSavedAt` (the `savedAt` the admin's change started from; null for the first save). The server returns **409** when the stored `current` has another `savedAt`.
  - The client reloads and shows `Strings.MasterChanged = "Dữ liệu tổng vừa được người khác lưu — đã tải lại, hãy làm lại thao tác."`. Nothing is lost.
- **No UI-thread server calls in server mode:** every command of Danh sách máy, Duyệt máy, Sửa chữa and Quản trị that calls the server runs it with `Task.Run` (async relay commands), as `LoadAsync` does since 2b. Folder mode stays synchronous or async; behaviour and tests are unchanged.

## Review Focus

1. **Two admins approve different machines at the same moment.** The second gets `Strings.MasterChanged` and a reloaded list; both machines end up in Dữ liệu tổng after the second redoes the approval; no pending row is lost. → test in Task 5.
2. **An admin changes its own password, then logs in on another PC.** The signing key unwraps with the new password; the old password no longer unwraps it. → test in Task 4.
3. **The server is switched off while an admin clicks Duyệt / Lưu / Xóa.** The window keeps responding; the error line shows `Strings.ServerUnreachable`; the click can be repeated after reconnecting without duplicates. → test in Task 5.
4. **A Cán bộ đơn vị account whose unit was later deleted from Đơn vị.** Login still works; the setup screen shows the account's unit; Quản trị › Người dùng flags it "⚠ đơn vị không còn trong danh sách". → test in Task 6.
5. **Publishing a catalog change while a client is downloading an old version's blob.** The old blob stays on the server until no catalog entry references it (removal deletes only unreferenced blobs), so the running install finishes. → test in Task 1.

---

### Task 1: Server — admin key custody, account admin, sessions, guest, logs, blob cleanup, master check

**Files:**
- Create: `src/Installer.Server/Admin/AccountAdminEndpoints.cs`, `src/Installer.Server/Admin/LogReadEndpoints.cs`
- Modify: `src/Installer.Server/Auth/Accounts.cs`, `src/Installer.Server/Auth/AuthEndpoints.cs` (login reply), `src/Installer.Server/Machines/MasterEndpoints.cs` (409), `src/Installer.Server/Vault/AdminUploadEndpoints.cs` (blob delete), `src/Installer.Core/Server/Contracts.cs`
- Test: `tests/Installer.Server.Tests/AccountAdminTests.cs`, `tests/Installer.Server.Tests/LogReadTests.cs`, extend `MasterEndpointTests`, `AdminUploadTests`

**Interfaces (all Admin-only unless stated; others → 403):**
- **Login reply:** `LoginResponse` gains `string? WrappedSigningKeyB64, string? SigningSaltB64`, filled only for Admin accounts that have one.
- **Accounts:**
  - `GET /api/admin/accounts` → `AccountInfo[]` with `AccountInfo(string Username, AccountRole Role, string? Unit, bool MustChange, bool HasSigningKey, LiveSessionInfo? Session)` and `LiveSessionInfo(string Machine, DateTimeOffset Since, DateTimeOffset Beat)`.
  - `POST /api/admin/accounts` (`AccountPush` + optional `WrappedSigningKeyB64`, `SigningSaltB64`).
  - `DELETE /api/admin/accounts/{username}`.
  - `POST /api/admin/accounts/units` with body `{ password }` → `{ created: string[] }` (bulk, rules above).
  - `PUT /api/admin/accounts/{username}/signing-key` (`{ wrappedB64, saltB64 }`). Allowed for Admin on any Admin account, and for the session's own account when it changes its own password.
  - `POST /api/admin/sessions/{username}/release` (Gỡ khóa).
- **Guest:** `GET/PUT /api/admin/settings/guest` (`{ enabled }`; the setting key `guest` from 2a).
- **Logs:** `GET /api/admin/logs?from=&to=&action=&user=&host=&skip=&take=` → `LogEntry[]` newest first, `take` ≤ 1000. `action=scan` returns the full scan entries for Lịch sử quét.
- **Blobs:** `DELETE /api/admin/blobs/{blobFile}`. 409 while any entry of the stored catalog references it (Review Focus 5).
- **Master:** `PUT /api/master` body becomes `MasterSave(MasterBlob Blob, DateTimeOffset? BasedOnSavedAt)`; 409 when the stored savedAt differs.

- [ ] **Step 1: Write the failing tests:**
  - `Admin_login_returns_its_wrapped_key_and_centre_gets_none`
  - `Bulk_unit_accounts_get_the_shared_password_must_change_and_skip_existing_names`
  - `Unit_account_needs_a_listed_unit` (400)
  - `Demoting_an_admin_drops_its_key_and_ends_its_sessions`
  - `Release_frees_a_live_session_lock`
  - `Logs_filter_page_and_scan_entries`
  - `Referenced_blob_cannot_be_deleted`
  - `Master_save_based_on_an_old_version_is_409_and_nothing_changes`
  - `Non_admin_gets_403_on_every_admin_route` (Theory)
- [ ] **Step 2: Run** `dotnet test tests/Installer.Server.Tests --filter "AccountAdminTests|LogReadTests|MasterEndpointTests|AdminUploadTests"`. Expected: FAIL.
- [ ] **Step 3: Implement.** Every write runs in one `BEGIN IMMEDIATE` transaction; validate the inputs (null/empty/size) as in 2b.
- [ ] **Step 4: Run** `dotnet test tests/Installer.Server.Tests`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(server): admin key custody, account and session administration, guest switch, log reading, safe blob cleanup and an optimistic check on Dữ liệu tổng`

---

### Task 2: Client admin calls and key upload at push

**Files:**
- Modify: `src/Installer.Core/Server/ServerClient.cs` (one bounded method per Task 1 route), `src/Installer.Core/Server/VaultPush.cs` (upload the signing key wrapped with the server admin's password after the catalog push), `src/Installer.Core/Server/ServerMachineData.cs` (`SaveMaster` sends `BasedOnSavedAt` = the savedAt of its last `ReadMaster`; a 409 → `MasterChangedException(Strings.MasterChanged)`), `src/Installer.Core/Vault/Exceptions.cs`, `src/Installer.Core/Strings.cs`
- Modify: `src/Installer.Packager/Program.cs` (`push-server` already reads the server-admin password; pass it to `VaultPush`)
- Test: `tests/Installer.Server.Tests/AdminClientTests.cs`, extend `VaultPushTests`, `ServerMachineDataTests`

**Interfaces:**
- Produces:
  - `ServerClient.ListAccountsAsync`, `SaveAccountAsync(AccountPush, string? wrappedKeyB64, string? saltB64)`, `DeleteAccountAsync`, `CreateUnitAccountsAsync(string password) -> string[]`, `PutSigningKeyAsync(string user, string wrappedB64, string saltB64)`, `ReleaseSessionAsync`, `GetGuestAsync`, `SetGuestAsync(bool)`, `ReadLogsAsync(LogQuery q) -> LogEntry[]`, `DeleteBlobAsync`.
  - `public static class AdminKey { public static (string WrappedB64, string SaltB64) Wrap(byte[] signingKey, string password); public static byte[]? Unwrap(string? wrappedB64, string? saltB64, string password, byte[] signingPublicSpki); }`. `Unwrap` returns null when the result does not match the public key, the same check as `VaultStore.Unlock`.
  - `VaultPush.RunAsync(…, string serverAdminPassword, …)` overload.

- [ ] **Step 1: Write the failing tests:**
  - `Pushed_server_admin_can_unwrap_the_vault_signing_key_after_login`
  - `Wrong_password_unwraps_nothing`
  - `Second_admin_save_based_on_a_stale_read_throws_MasterChanged`
  - `Every_admin_call_maps_403_to_UnauthorizedAccess`
- [ ] **Step 2: Run** the filters. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(core): admin calls on the client, signing key wrapped for the server admin at push, Dữ liệu tổng saves carry the version they were based on`

---

### Task 3: `IAdminBackend` and the folder implementation (Quản trị unchanged in folder mode)

**Files:**
- Create: `src/Installer.Core/Vault/IAdminBackend.cs`, `src/Installer.Core/Vault/FolderAdminBackend.cs`
- Modify: `src/Installer.App/ViewModels/AdminViewModel.cs` (and `PackageEditorViewModel.cs` where it reaches `VaultAdmin` / `VaultSession`), `src/Installer.App/AppServices.cs` (folder admin passes `new FolderAdminBackend(session, iconFromExe, logsDir, fallbackDir)`)
- Modify tests: only the constructor wiring of the helpers that build `AdminViewModel` / `PackageEditorViewModel`; no assertion changes.

**Interfaces:**
- Produces (members = exactly what `AdminViewModel` / `PackageEditorViewModel` use today; read them first):

```csharp
public interface IAdminBackend
{
    string Username { get; }
    Catalog Catalog { get; }                     // refreshed after each change
    bool IsServer { get; }
    // catalog edits (today's VaultAdmin members, same signatures and rules)
    PackageEntry AddPackage(string sourceFolder);
    PackageEntry UpdatePackage(string id, string sourceFolder, bool keepOld, string? replaceVersion = null);
    PackageEntry UpdatePackageInfo(string id, string version, PackageEntry updated);
    Task<PackageEntry> UpdatePackageFilesAsync(PackageDraft d, bool keepOld, Func<TempWorkspace> workspaceFactory, CancellationToken ct);
    void RemovePackage(string id, string? version);
    int FillMissingIcons(Func<TempWorkspace> workspaceFactory, CancellationToken ct = default);
    void UpdateUnits(List<string> units);
    void UpdateSettings(/* same parameters as VaultAdmin.UpdateSettings */);
    Bundle AddBundle(Bundle b); Bundle UpdateBundle(Bundle b); void RemoveBundle(string id);
    void SetPackagesHidden(IEnumerable<(string Id, string Version)> rows, bool hidden);   // today's Ẩn/Hiện path
    // users and sessions
    IReadOnlyList<AdminUser> Users();            // AdminUser(Username, AccountRole Role, string? Unit, bool MustChange, LiveSessionInfo? Session)
    void SaveUser(string username, AccountRole role, string? unit, string? newPassword);   // add or update; folder maps Centre↔UserRole.User and refuses Unit/Guest
    void RemoveUser(string username);
    IReadOnlyList<string> CreateUnitAccounts(string password);   // folder: throws NotSupportedException (button hidden)
    void ReleaseSession(string username);
    bool GuestEnabled { get; } void SetGuest(bool enabled);
    // logs and history
    IReadOnlyList<LogEntry> ReadLogs(LogQuery q);
    string DuLieuDir(string packageId);          // folder: <root>\DuLieu\<id>; server: a temp staging folder uploaded by the next publish
}
```

- `FolderAdminBackend` forwards to today's code paths unchanged.

- [ ] **Step 1: Change the test helpers** to build through `FolderAdminBackend`. Run `dotnet test tests/Installer.App.Tests`. Expected: FAIL to compile.
- [ ] **Step 2: Refactor** `AdminViewModel` / `PackageEditorViewModel` onto `IAdminBackend`. No `VaultSession`, `VaultAdmin`, `SessionLocks` or `EncryptedLog` reference may remain in them (grep).
- [ ] **Step 3: Run** `dotnet test`. Expected: PASS with every existing assertion unchanged.
- [ ] **Step 4: Commit** — `refactor(app): Quản trị works through IAdminBackend; folder mode unchanged`

---

### Task 4: `ServerAdminBackend`

**Files:**
- Create: `src/Installer.Core/Server/ServerAdminBackend.cs`
- Test: `tests/Installer.Server.Tests/ServerAdminBackendTests.cs`

**Interfaces:**
- Consumes: Task 1/2 routes and client methods, `CatalogHeader.Build/Sign`, `PackageBuilder.Build(sourceFolder, vaultRoot, iconFromExe)`, `AdminKey`.
- Produces: `public sealed class ServerAdminBackend(ServerClient client, Guid vaultId, string signingPublicKeyB64, byte[] signingPrivateKey, Func<string, byte[]?>? iconFromExe) : IAdminBackend`.
  - **Catalog writes:** build into a temp vault folder under `%ProgramData%\SecureInstaller\work\<guid>` (created with `SecureDirectory.CreateProtected`), upload the new blob, docs and DuLieu staging files, push the signed catalog with version + 1, delete the temp folder in `finally`.
  - **Removal and keep-old:** after the push, delete blobs no longer referenced (the server refuses referenced ones).
  - **Repack and icons:** need an existing blob; download it with `ResumableDownload` and the package key from the full catalog (admins get every key).
  - **Users:**
    - adding or resetting an Admin wraps the session's signing key with the new password (`AdminKey.Wrap`);
    - demoting drops it;
    - changing one's own password re-wraps (`PutSigningKeyAsync`).
  - **Sessions, guest, logs:** forwarded to the server calls.
  - Every server call is bounded (30 s); the members block on async calls (safe: `ConfigureAwait(false)`), and Task 5/6 call them off the UI thread.

- [ ] **Step 1: Write the failing tests** (TestServer + pushed vault):
  - `Add_package_publishes_blob_and_signed_catalog_and_a_centre_client_can_install_it` (no execution: decrypt the blob with the handed-out key)
  - `Removing_a_version_deletes_its_unreferenced_blob_but_keep_old_keeps_it`
  - `New_admin_created_by_an_admin_can_unwrap_the_key_and_publish` (Review Focus 2 part)
  - `Own_password_change_rewraps_the_key_old_password_no_longer_unwraps_it` (Review Focus 2)
  - `Bulk_unit_accounts_through_the_backend`
- [ ] **Step 2: Run** `dotnet test tests/Installer.Server.Tests --filter ServerAdminBackendTests`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(core): ServerAdminBackend — publish packages, settings and accounts through the server with the admin key kept on the admin PC`

---

### Task 5: The 2b must-dos — async server commands, safe write order, Dữ liệu tổng conflicts

**Files:**
- Modify: `src/Installer.App/ViewModels/MachinesViewModel.cs`, `src/Installer.App/ViewModels/MachineDialogs.cs`, `src/Installer.App/ViewModels/RepairViewModel.cs`, `src/Installer.App/ViewModels/EditPendingViewModel.cs` (if needed)
- Test: `tests/Installer.App.Tests/ServerModeTests.cs`, `tests/Installer.App.Tests/AdminViewModelTests.cs` (new tests only; existing assertions unchanged)

**Interfaces:**
- **Async commands:** these become `[RelayCommand]` async commands whose `IMachineData` calls run in `Task.Run`, with the result applied on the UI thread:
  - approve, discard, edit pencil, import, delete from master, restore backup, restore removed;
  - repair save, Hoàn thành and delete;
  - Transfer to repair.
  - While one runs, the screen's commands are disabled (`IsBusy`).
  - Folder mode runs the same code (fast locally); results and messages stay identical.
- **Safe orders** (no data lost when the second call fails):
  - EditPending: `AddPending(edited)` first, then `RemovePending(old ids)` only when the ids changed.
  - Delete/approve: `AppendRemoved(rows)` before `SaveMaster`. A stray "removed" entry is harmless and restorable; a lost one is not.
- **Conflicts:** a `MasterChangedException` from `SaveMaster` triggers a reload, `Error = Strings.MasterChanged`, and leaves pending rows untouched.

- [ ] **Step 1: Write the failing tests:**
  - `Approve_on_a_blocked_server_returns_at_once_and_shows_unreachable_without_duplicates` (Review Focus 3: gated fake; release with failure; re-run approve after recovery; master holds each machine once)
  - `Concurrent_approvals_second_gets_master_changed_and_keeps_its_pending_rows` (Review Focus 1: fake whose `SaveMaster` throws `MasterChangedException` once)
  - `Edit_pending_failing_remove_keeps_the_edited_entry`
  - `Delete_from_master_writes_removed_first`
- [ ] **Step 2: Run** `dotnet test tests/Installer.App.Tests`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS with every existing assertion unchanged.
- [ ] **Step 5: Commit** — `fix(app): machine and repair commands never block on the server, write in a safe order and handle a Dữ liệu tổng conflict`

---

### Task 6: Server-mode admin lands in Quản trị; Người dùng with four roles

**Files:**
- Modify: `src/Installer.App/AppServices.cs`, `src/Installer.App/ClientSession.cs`, `src/Installer.App/ViewModels/AdminViewModel.cs` (Người dùng tab state), `src/Installer.App/Views/AdminView.xaml` (Người dùng tab only)
- Test: `tests/Installer.App.Tests/ServerModeTests.cs`, `tests/Installer.App.Tests/AdminViewModelTests.cs`

**Interfaces:**
- **Admin login in server mode:**
  - When `AdminKey.Unwrap` succeeds:
    - the session gets `ServerAdminBackend` and `ServerMachineData` with the key;
    - the admin lands on Tổng quan once per login (as folder admins do), with Quản trị, Danh sách máy, Duyệt máy and Sửa chữa in the side panel;
    - "Cài phần mềm" stays hidden (admins never install).
  - Without a key: the 2a notice page, unchanged.
- **Người dùng tab, server mode:**
  - **Role:** Quản trị / Cán bộ trung tâm / Cán bộ đơn vị.
  - **Unit:** a box (suggestions from `Catalog.Units`) shown for Cán bộ đơn vị.
  - **List columns:**
    - "Đơn vị";
    - "Phiên đang mở" + "Gỡ khóa" (as today);
    - "⚠ đơn vị không còn trong danh sách" when a unit account's unit left the list (Review Focus 4);
    - "Đổi mật khẩu lần đầu" for must_change.
  - **Bulk:** a "Tạo tài khoản cho các đơn vị" button opens a dialog with the password typed twice. Result: `"Đã tạo N tài khoản đơn vị (mật khẩu ban đầu chung, phải đổi ở lần đăng nhập đầu)."`
  - **Guest switch:** as today, through the backend.
  - Folder mode: the tab is unchanged.
- **UI:**
  - The Người dùng tab changes are XAML. **Before editing XAML:** render mockups (temporary Zz render file, deleted after use) of the tab with the four-role form, the unit box and the bulk dialog, show the .png to the user, wait for approval, and record the approved design in this plan.
  - After coding, render the real tab and get approval before any test build.

**Approved design (2026-12-01, shots 190/191):**
- **Người dùng, server mode (190):**
  - Header: "Người dùng" + subtitle "Máy chủ chỉ có một tài khoản quản trị. Gỡ khóa phiên ở cột “Phiên đang mở” khi máy đó đã tắt bất thường."; on the right the Chế độ khách switch, a secondary "Tạo tài khoản cho các đơn vị" and a primary "+ Thêm tài khoản".
  - List card: tick + STT (select-all), avatar letter + Tên đăng nhập, Vai trò pill (Quản trị blue, Cán bộ trung tâm grey, Cán bộ đơn vị green), Đơn vị ("—" if none), Phiên đang mở ("host · từ HH:mm", own "(bạn)") with "Gỡ khóa" in its own column, Ghi chú pills ("Đổi mật khẩu lần đầu" amber, "⚠ Đơn vị đã bị xóa khỏi danh sách" red). The picked row is lifted.
  - Form card under the list, "Sửa tài khoản X" / "Thêm tài khoản": five fields on one row (Tên đăng nhập locked when editing, Vai trò combo Cán bộ trung tâm / Cán bộ đơn vị — the admin row shows "Quản trị" locked, Đơn vị with "Có phải là:" suggestions from the unit list, Mật khẩu mới, Nhập lại mật khẩu mới), the hint line, then equal-width Xóa tài khoản / Hủy / Lưu (Lưu primary).
- **Bulk dialog (191):** title, description, blue band "**Sẽ tạo N tài khoản** · M đơn vị đã có tài khoản được giữ nguyên.", two password boxes side by side, equal-width Hủy / Tạo tài khoản.
- Folder mode: the Người dùng tab is unchanged. Side panel: "Cài phần mềm" hidden for the server admin.
- Real screens: 194 (server), 195 (dialog), 196 (folder, unchanged).

- [ ] **Step 1: Write the failing tests:**
  - `Server_admin_with_key_lands_on_dashboard_with_admin_items_and_no_install_item`
  - `Server_admin_without_key_gets_the_notice`
  - `Users_tab_server_mode_saves_a_unit_account_and_requires_its_unit`
  - `Unit_account_whose_unit_left_the_list_is_flagged_and_still_logs_in` (Review Focus 4)
  - `Bulk_dialog_requires_the_password_twice_and_reports_the_count`
- [ ] **Step 2: Run** `dotnet test tests/Installer.App.Tests --filter "ServerModeTests|AdminViewModelTests"`. Expected: FAIL.
- [ ] **Step 3: Mockups** shown to the user. Wait for approval.
- [ ] **Step 4: Implement** as approved.
- [ ] **Step 5: Run** `dotnet test`. Expected: PASS. Render the real screens and get approval before any build.
- [ ] **Step 6: Commit** — `feat(app): server admins manage Quản trị from their PC — four roles, unit accounts in bulk, sessions, guest, Nhật ký`

---

### Task 7: Phần mềm — "Cán bộ đơn vị" / "Khách" columns (approved shot 140)

**Files:**
- Modify: `src/Installer.App/ViewModels/AdminViewModel.cs` (`AdminPackageRow.ForUnit/ForGuest`, commands `ShowTickedToUnit`, `ShowTickedToGuest`, `ClearUnitAndGuest`), `src/Installer.App/Views/AdminView.xaml` (Phần mềm tab), `src/Installer.Core/Vault/IAdminBackend.cs` + both backends (`SetVisibility(IEnumerable<(string Id, string Version)> rows, bool? forUnit, bool? forGuest)`)
- Test: `tests/Installer.App.Tests/AdminViewModelTests.cs`

**Interfaces:**
- **Columns:** "Cán bộ đơn vị" and "Khách" tick columns beside "Hiện"; they are dimmed when Hiện is off. The design is approved shot 140.
- **Ticked bar:** "Cho cán bộ đơn vị thấy", "Cho khách thấy", "Bỏ đơn vị và khách" (equal widths).
- **Server mode only:** in folder mode the columns and buttons are hidden (roles do not exist there).
- New versions and repacks inherit `ForUnit` / `ForGuest`, as `Hidden` does today.

- [ ] **Step 1: Write the failing tests:**
  - `Unit_and_guest_ticks_publish_and_new_versions_inherit_them`
  - `Bulk_bar_sets_and_clears_both_flags`
  - `Columns_hidden_in_folder_mode`
- [ ] **Step 2: Run** `dotnet test tests/Installer.App.Tests --filter AdminViewModelTests`. Expected: FAIL.
- [ ] **Step 3: Implement** the XAML exactly as shot 140, with "Bỏ đơn vị và khách" as the third button.
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS. Render the real tab and show it to the user before any build.
- [ ] **Step 5: Commit** — `feat(app): Phần mềm shows who may see each package (Cán bộ đơn vị, Khách) with bulk actions`
