# SecureInstaller Server — Plan 2b: Shared data on the server — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The machine data that today lives in files next to the exe moves onto the server, so Danh sách máy, Duyệt máy, Sửa chữa and Tổng quan work for Cán bộ trung tâm in server mode. The data is Dữ liệu tổng, Chờ duyệt, Bỏ qua, Máy đã xóa, Sổ sửa chữa and the sổ máy quét. Every role's scans are recorded on the server.

**Architecture:**
- One Core interface, `IMachineData`, has two implementations:
  - `FileMachineData`: today's files, wrapping `MasterDb` / `MasterStore` / `RepairStore` / `ScanBook` unchanged.
  - `ServerMachineData`: HTTP to new server endpoints.
- The view models take `IMachineData` instead of paths and `VaultSession`. Folder-vault mode behaves exactly as today.
- The server keeps each list in SQLite and applies the same merge rules (`MachineSystemCompare.Compatible`) through pure list helpers extracted from `MasterStore`.
- Dữ liệu tổng is a JSON blob signed by the admin key. The server checks the signature before storing it and keeps the previous valid version as backup. The client checks the signature again on read.

**Tech Stack:** as Plan 2a: .NET 8 `net8.0-windows`, ASP.NET Core minimal APIs, `Microsoft.Data.Sqlite`, xUnit + `Microsoft.AspNetCore.Mvc.Testing`.

**Spec:** `docs/superpowers/specs/2026-11-29-secureinstaller-server-design.md` (§5.7 data on the server, §6 roles). It builds on Plan 2a, `docs/superpowers/plans/2026-11-29-secureinstaller-server-2a-foundation.md`, and its backlog `docs/superpowers/backlog-server-2a.md`. Branch: `feat/server-2a`.

## Scope decisions (made while planning; the spec is silent on them)

- **Moved to 2c:** live sessions (Người dùng › "Gỡ khóa") and log reading (Quản trị › Nhật ký). They are admin screens, and an Admin session still lands on the notice page until 2c.
- **Admin-only writes:** saving Dữ liệu tổng, restoring its backup, approving, discarding, the editing pencil and "Thêm đơn vị" all need the admin signing key.
  - The server API for them exists in 2b and is tested.
  - In the app they stay disabled for Cán bộ trung tâm (`IsAdmin` false, today's tooltip `MachinesViewModel.AdminOnly`).
  - The admin's path to them comes with 2c.
- **Cán bộ đơn vị and Khách** do not read Dữ liệu tổng. The rename warning on the setup screen (`MachineSystemCompare.NameTakenBy`) is skipped for them. Their scans are still recorded in the sổ máy quét.
- **Importing the old files** (Dữ liệu tổng, CSVs, old scan books) stays in 2e.

## Global Constraints

- Everything in Plan 2a's Global Constraints still holds: roles, visibility, sessions, pinning, Vietnamese strings, mockup approval for UI changes, portable mode unchanged, tests with `Dự án 1` paths, never execute installers in tests, commit trailer.
- **Server role rules** (enforced by the server, each tested; anything else → 403):

| Data | Read | Write |
|---|---|---|
| Dữ liệu tổng (+ backup info) | Admin, Centre | save / restore backup: Admin, signature checked against the vault signing key |
| Chờ duyệt | Admin, Centre | add: any non-guest session; remove: Admin |
| Bỏ qua | Admin, Centre | append: Admin |
| Máy đã xóa | Admin, Centre | append: Admin |
| Sổ sửa chữa | Admin, Centre | upsert / delete: Admin, Centre |
| Sổ máy quét | Admin, Centre | append: every session, guest included (username taken from the session) |

- **Merge rules are the existing ones, unchanged:**
  - adding a pending machine replaces a compatible one already waiting (`MachineSystemCompare.Compatible`);
  - removing pending entries drops every compatible entry;
  - repairs are upserted by `Id`;
  - the edited flag (`PendingEntry.Edited`) round-trips.
- **Dữ liệu tổng on the server:**
  - payload = `{ savedAt, machines }` JSON plus an ECDSA signature by the admin key;
  - each successful save keeps the previous valid version as the backup;
  - the client throws `MasterTamperedException` when the signature does not verify with `ServerConfig.SigningPublicKeyB64`.
- Server writes to one list are serialized: SQLite transaction + read-modify-write inside it. Two Centre users adding pending machines at the same moment must both land.

## Review Focus

1. **Two Cán bộ trung tâm save repairs or add pending machines at the same moment.** Both records are kept; neither overwrites the other. → test in Task 3.
2. **A Dữ liệu tổng blob edited on the server's disk or sent with a bad signature.** The server refuses the save (400). A client reading a damaged stored blob shows the red "Khôi phục bản sao lưu" banner (`MasterTamperedException`) instead of using it. → tests in Task 4 and Task 5.
3. **A Cán bộ đơn vị or Khách calling the machine or repair endpoints directly.** 403 everywhere except appending a scan. → Theory test in Task 3.
4. **Server unreachable while Danh sách máy or Sửa chữa is open.** The screen shows `Strings.ServerUnreachable` in its error line and keeps what it already showed; nothing crashes. → test in Task 6.
5. **Folder-vault mode after the refactor.** Every existing Machines / Repair / Dashboard test passes unchanged except for constructor wiring in test helpers. → Task 2's full suite run.

---

### Task 1: `IMachineData` and the folder implementation

**Files:**
- Create: `src/Installer.Core/Scanning/IMachineData.cs`, `src/Installer.Core/Scanning/FileMachineData.cs`
- Modify: `src/Installer.Core/Scanning/MasterStore.cs` (extract pure list helpers used by the path functions: `public static List<PendingEntry> MergePending(List<PendingEntry> all, IEnumerable<PendingEntry> add)`, `public static int RemoveCompatible(List<PendingEntry> all, IEnumerable<string> ids)`; the path functions call them)
- Test: `tests/Installer.Core.Tests/Scanning/FileMachineDataTests.cs`

**Interfaces:**
- Produces:

```csharp
public interface IMachineData
{
    bool CanWriteMaster { get; }                       // admin key available
    List<SystemMachine> ReadMaster();                  // MasterTamperedException on a bad file/blob
    void SaveMaster(IEnumerable<SystemMachine> machines);
    (DateTimeOffset SavedAt, int Count)? MasterBackupInfo();
    void RestoreMasterBackup();
    bool MigrateMasterFromCsv(string csvPath);         // folder mode only; server returns false
    List<PendingEntry> ReadPending();
    void AddPending(IEnumerable<PendingEntry> add);
    void RemovePending(IEnumerable<string> ids);
    List<(string Ids, DateTimeOffset At)> ReadIgnored();
    void AppendIgnored(IEnumerable<string> ids, DateTimeOffset at);
    List<(DateTimeOffset At, SystemMachine Machine)> ReadRemoved();
    void AppendRemoved(IEnumerable<SystemMachine> removed);
    List<RepairRecord> ReadRepairs();
    void UpsertRepair(RepairRecord record);
    void DeleteRepair(string id);
    List<ScanBookEntry> ReadScanBook();
    void AppendScanBook(ScanBookEntry entry);
}
```

  - `FileMachineData(VaultSession session, string root, string logsDir, string fallbackDir)` maps each member to today's calls:
    - master → `MasterDb.For(session)`;
    - queues → `MasterStore.*` with `root` + the existing file-name constants (`MasterStore.PendingFileName`, `MasterStore.IgnoredFileName`, `"danh-sach-bi-xoa.csv"`);
    - repairs → `RepairStore.*` with `Path.Combine(root, RepairStore.FileName)`;
    - scan book → the current `MachinesViewModel` loading logic (logs + fallback dirs, one-time copy from old full logs with `ScanBook.IsBuilt/MarkBuilt`) and `AppServices.LogScan`'s append (logs dir, else fallback).
    - Move that logic out of `MachinesViewModel` / `AppServices` into here, without duplicating it.

- [ ] **Step 1: Write the failing tests:**
  - `Pending_add_replaces_a_compatible_entry_and_remove_drops_compatible_ones` (via `FileMachineData` in a temp dir `Dự án 1`)
  - `Repairs_upsert_by_id_and_delete`
  - `Scan_book_append_then_read_returns_the_entry`
  - `Master_save_needs_the_admin_key_and_keeps_a_backup` (admin `VaultSession` from `VaultStore.Create`; non-admin `CanWriteMaster == false` and `SaveMaster` throws `NotAdminException`)
  - `MergePending_and_RemoveCompatible_match_the_path_functions` (same inputs through both give the same list)
- [ ] **Step 2: Run** `dotnet test tests/Installer.Core.Tests --filter FileMachineDataTests`. Expected: FAIL (types missing).
- [ ] **Step 3: Implement** the interface, the helpers and `FileMachineData`.
- [ ] **Step 4: Run** `dotnet test tests/Installer.Core.Tests`. Expected: PASS.
- [ ] **Step 5: Commit** — `refactor(core): IMachineData with a folder implementation over the existing machine files`

---

### Task 2: View models and app wiring on `IMachineData` (folder mode unchanged)

**Files:**
- Modify: `src/Installer.App/ViewModels/MachinesViewModel.cs`, `src/Installer.App/ViewModels/MachineDialogs.cs` (`RemovedMachinesViewModel`, `TransferToRepairViewModel`), `src/Installer.App/ViewModels/RepairViewModel.cs`, `src/Installer.App/AppServices.cs`, `src/Installer.App/ClientSession.cs`
- Modify tests: the helpers that build these view models (`AdminViewModelTests.Mv`, `RepairViewModelTests.Make`, any other constructor call); assertions stay as they are.

**Interfaces:**
- Consumes: `IMachineData`, `FileMachineData` (Task 1).
- Produces:
  - `MachinesViewModel(IMachineData data, string username, bool isAdmin, IReadOnlyList<string> units, Func<List<string>, string?>? updateUnits, Func<string?> pickFile, Func<string, string?> pickSaveAs, Func<string, bool> confirm, Action onBack, Func<object, bool>? showDialog = null, Func<DateTime>? today = null)`.
    - `updateUnits` returns null or an error message; folder mode passes `VaultAdmin(session).UpdateUnits` for admins, null otherwise.
    - "Thêm đơn vị" is disabled when it is null.
  - `RemovedMachinesViewModel(IMachineData data, bool isAdmin, Func<string, string?> pickSaveAs, Func<string, bool> confirm)`
  - `TransferToRepairViewModel(IReadOnlyList<PendingMachineRow> rows, IReadOnlyList<string> units, string receiver, IMachineData data, Func<DateTime> today)`
  - `RepairViewModel(IMachineData data, string receiver, SystemMachine? thisMachine, Func<DateTime> today, Func<string, string?> pickSaveAs, Func<string, bool> confirm, Action onBack, IReadOnlyList<string>? units = null)`. Machines typed by hand go to `data.AddPending`; the master comes from `data.ReadMaster`.
  - `ClientSession` gains `IMachineData? Data`. Folder mode sets it to `new FileMachineData(vault, root, logsDir, fallbackDir)` for non-guest sessions; null otherwise.
  - `AppServices` reads and writes through `session.Data`:
    - `ShowMachines`, `ShowRepair`, `ShowDashboard`, `CountPendingAsync`;
    - `NameCheck`: `Data?.ReadMaster`, no check when null;
    - the login proposal: `MasterStore.ProposeFromLogin` becomes `ProposeFromLogin(IReadOnlyList<SystemMachine> master, IMachineData data, SystemMachine me)`, keeping its rules;
    - `LogScan`: `Data.AppendScanBook`.
  - No direct `MasterDb` / `MasterStore` file path / `RepairStore` / `ScanBook` call remains in `Installer.App` (grep proves it).

- [ ] **Step 1: Change the test helpers** to the new constructors. Run `dotnet test tests/Installer.App.Tests`. Expected: FAIL to compile.
- [ ] **Step 2: Refactor** the view models and `AppServices` as above.
- [ ] **Step 3: Run** `dotnet test` (all three projects). Expected: PASS with every existing assertion unchanged (Review Focus 5). Then run `grep -rn "MasterDb\.\|RepairStore\.\|ScanBook\.\|MasterStore\.\(Read\|Add\|Remove\|Append\|Save\)" src/Installer.App` → only `FileMachineData` construction sites, no data calls.
- [ ] **Step 4: Commit** — `refactor(app): machine, approval, repair and dashboard screens read and write through IMachineData`

---

### Task 3: Server lists — Chờ duyệt, Bỏ qua, Máy đã xóa, Sổ sửa chữa, sổ máy quét

**Files:**
- Modify: `src/Installer.Server/Data/ServerDb.cs` (tables `pending(json TEXT, ids TEXT, at TEXT)`, `ignored(ids TEXT, at TEXT)`, `removed(at TEXT, json TEXT)`, `repairs(id TEXT PRIMARY KEY, json TEXT)`, `scanbook(ts TEXT, username TEXT, json TEXT)`; `EnsureSchema` stays idempotent)
- Create: `src/Installer.Server/Machines/MachineEndpoints.cs`
- Modify: `src/Installer.Core/Server/Contracts.cs` (wire DTOs: `PendingDto(DateTimeOffset At, string Source, SystemMachine Machine, bool Edited)`, `IgnoredDto(string Ids, DateTimeOffset At)`, `RemovedDto(DateTimeOffset At, SystemMachine Machine)`; `RepairRecord` and `ScanBookEntry` travel as they are)
- Test: `tests/Installer.Server.Tests/MachineEndpointTests.cs`

**Interfaces:**
- Produces (all under `MapAuthorized()`, role rules from Global Constraints):
  - `GET/POST /api/machines/pending` (POST body `PendingDto[]`, server applies `MasterStore.MergePending`)
  - `POST /api/machines/pending/remove` (body `string[] ids`, `MasterStore.RemoveCompatible`)
  - `GET/POST /api/machines/ignored`
  - `GET/POST /api/machines/removed`
  - `GET /api/repairs`, `PUT /api/repairs/{id}` (body `RepairRecord`, id must match), `DELETE /api/repairs/{id}`
  - `GET /api/scanbook`, `POST /api/scanbook` (body `ScanBookEntry`; the stored `User` is the session's username)
  - Each write runs in one `BEGIN IMMEDIATE` transaction: read, apply the helper, write.

- [ ] **Step 1: Write the failing tests:**
  - `Pending_add_merges_compatible_machines_and_edited_flag_round_trips`
  - `Concurrent_pending_adds_and_repair_saves_all_land` (Review Focus 1: 20 parallel calls from two Centre sessions → 20 distinct entries/records)
  - `Unit_and_guest_get_403_on_every_machine_and_repair_endpoint_but_can_append_a_scan` (Review Focus 3, Theory)
  - `Centre_cannot_remove_pending_or_append_ignored_or_removed`
  - `Scan_book_entry_user_comes_from_the_session`
  - `Repair_put_with_mismatched_id_is_400`
- [ ] **Step 2: Run** `dotnet test tests/Installer.Server.Tests --filter MachineEndpointTests`. Expected: FAIL.
- [ ] **Step 3: Implement** the tables and endpoints.
- [ ] **Step 4: Run** `dotnet test tests/Installer.Server.Tests`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(server): pending, ignored, removed, repair and scan-book lists with the shared merge rules and role checks`

---

### Task 4: Server Dữ liệu tổng (signed blob with backup)

**Files:**
- Create: `src/Installer.Server/Machines/MasterEndpoints.cs`
- Modify: `src/Installer.Server/Data/ServerDb.cs` (table `master(slot TEXT PRIMARY KEY, json TEXT, sig TEXT)`, slots `current` and `backup`)
- Modify: `src/Installer.Core/Server/Contracts.cs` (`MasterBlob(string Json, string SigB64)`; `Json` is the `{ savedAt, machines }` payload serialized with `Json.Options`)
- Create: `src/Installer.Core/Scanning/MasterBlob.cs` (`public static (string Json, string SigB64) Sign(IEnumerable<SystemMachine> machines, DateTimeOffset savedAt, byte[] signingPrivatePkcs8)`; `public static (DateTimeOffset SavedAt, List<SystemMachine> Machines) Open(string json, string sigB64, byte[] signingPublicSpki)`, which throws `MasterTamperedException`)
- Test: `tests/Installer.Server.Tests/MasterEndpointTests.cs`, `tests/Installer.Core.Tests/Scanning/MasterBlobTests.cs`

**Interfaces:**
- Produces:
  - `GET /api/master` → `MasterBlob` (404 when none)
  - `PUT /api/master` (Admin) → 204. Verified with `ServerVault.SigningPublicSpki`, else 400. The previous `current` becomes `backup` only when it still verifies.
  - `GET /api/master/backup-info` → `{ savedAt, count }` or 404
  - `POST /api/master/restore` (Admin) → backup becomes current; 404 when there is no backup.

- [ ] **Step 1: Write the failing tests:**
  - `Sign_then_open_round_trips_and_a_changed_byte_is_tampered` (Core)
  - `Admin_saves_master_and_the_previous_version_becomes_the_backup`
  - `A_bad_signature_is_refused_and_nothing_changes` (Review Focus 2)
  - `Centre_reads_but_cannot_save_or_restore`
  - `Restore_brings_back_the_backup`
- [ ] **Step 2: Run** the filters. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(server): Dữ liệu tổng as an admin-signed blob with a kept backup`

---

### Task 5: `ServerMachineData` (client)

**Files:**
- Create: `src/Installer.Core/Server/ServerMachineData.cs`
- Modify: `src/Installer.Core/Server/ServerClient.cs` (one method per endpoint of Tasks 3–4, same error mapping, every await `ConfigureAwait(false)`, each call bounded by a 30 s token so the synchronous `IMachineData` members cannot hang the UI)
- Test: `tests/Installer.Server.Tests/ServerMachineDataTests.cs`

**Interfaces:**
- Consumes: Task 3/4 endpoints, `MasterBlob`, `ServerClient`.
- Produces: `public sealed class ServerMachineData(ServerClient client, byte[] signingPublicSpki, byte[]? signingPrivateKey) : IMachineData`.
  - `CanWriteMaster` = key present (null in 2b).
  - `ReadMaster` verifies with `MasterBlob.Open` and returns an empty list on 404.
  - `MigrateMasterFromCsv` returns false.
  - The synchronous members block on the async client calls (safe: `ConfigureAwait(false)` throughout).

- [ ] **Step 1: Write the failing tests** (against `TestServer` with a pushed vault, reusing `VaultPushTests` helpers):
  - `Centre_reads_master_pending_repairs_and_scan_book_written_by_others`
  - `A_tampered_stored_master_reads_as_MasterTamperedException` (Review Focus 2: corrupt the `current` row in SQLite)
  - `Admin_key_saves_master_through_the_server` (pass the old vault's signing key)
  - `Unit_session_append_scan_works_and_read_master_is_unauthorized`
- [ ] **Step 2: Run** the filter. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(core): ServerMachineData — the machine screens' data over the server API`

---

### Task 6: Server mode opens the machine screens for Cán bộ trung tâm

**Files:**
- Modify: `src/Installer.App/AppServices.cs`, `src/Installer.App/ClientSession.cs`
- Test: `tests/Installer.App.Tests/ServerModeTests.cs`

**Interfaces:**
- Consumes: `ServerMachineData` (Task 5), the Task 2 view-model constructors.
- Produces:
  - **Data per role.** Server-mode `ClientSession.Data`:
    - Centre: `new ServerMachineData(client, cfgSigningKey, null)`.
    - Unit / Guest: a `ServerMachineData` used only for `AppendScanBook`. The app never opens the machine screens for them.
    - Admin: unchanged notice page.
  - **Side panel for Centre in server mode:** "Tổng quan", "Danh sách máy", "Duyệt máy", "Sửa chữa, cài đặt" join "Cài phần mềm", "Báo cáo quét", "Đổi mật khẩu". "Quản trị" stays hidden.
    - Approve, discard, edit, import, restore and "Thêm đơn vị" stay disabled (`IsAdmin` false, `updateUnits` null).
  - **Scans:** every scan in server mode appends a `ScanBookEntry` through `Data.AppendScanBook`. A failure is logged and swallowed, so a scan never fails because of it.
  - **Login proposal:** Centre sessions in server mode run `ProposeFromLogin` against `Data`.
  - **Server unreachable** while a machine screen loads or saves: the view model shows `ErrorText.ForUser(ex)` (= `Strings.ServerUnreachable`) in its `Error` and keeps its current rows.

- [ ] **Step 1: Write the failing tests:**
  - `Centre_server_session_shows_the_machine_and_repair_items_with_admin_actions_disabled`
  - `Unit_and_guest_server_sessions_hide_them_but_their_scans_reach_the_scan_book` (fake client recording `AppendScanBook`)
  - `Machine_screen_keeps_its_rows_and_shows_the_message_when_the_server_is_unreachable` (Review Focus 4: an `IMachineData` fake that throws `ServerUnreachableException` on the second load)
- [ ] **Step 2: Run** `dotnet test tests/Installer.App.Tests --filter ServerModeTests`. Expected: FAIL.
- [ ] **Step 3: Implement.** No XAML change is expected; the side-panel items already bind to their nullable commands. If any XAML change turns out to be needed: mockup and .png approval first (Global Constraints).
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS. Render the Centre's side panel and Danh sách máy in server mode to .png for the user before any test build.
- [ ] **Step 5: Commit** — `feat(app): Cán bộ trung tâm gets Tổng quan, Danh sách máy, Duyệt máy and Sổ sửa chữa in server mode; every role's scans reach the server scan book`
