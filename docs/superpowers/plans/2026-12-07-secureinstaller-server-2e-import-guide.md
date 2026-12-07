# SecureInstaller Server — Plan 2e: Import of the remaining data, server guide, VM checklist — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An admin moves everything a folder vault holds beyond the catalog onto the server in one command, and has a Vietnamese step-by-step guide and a VM checklist to install, fill and test the server.

**Architecture:**
- **Server:** two admin-only import routes keep the original user names of logs and scan-book lines; the existing queue routes skip exact duplicate rows, so every import write can be repeated.
- **Client:** a Core `DataPush` reads the folder vault through `FileMachineData` and `EncryptedLog`, and writes through `ServerClient`. A Packager command `push-data` runs it after `push-server`.
- **Docs:** the guide and the checklist are built from `docs/superpowers/backlog-server-2c.md` and `-2d.md`.

**Tech Stack:** as Plans 2a–2d. No new packages.

**Spec:** `docs/superpowers/specs/2026-11-29-secureinstaller-server-design.md` §8 (Chuyển dữ liệu từ kho hiện có), §9 (Kiểm thử); the roadmap row 2e in `docs/superpowers/plans/2026-11-29-secureinstaller-server-2a-foundation.md`. Branch `feat/server-2a`.

## Scope decisions (made while planning)

- **Separate command, after `push-server`:** `push-server` refuses a server that already has a catalog. `push-data` runs after it, so an interrupted data import never forces the catalog to be pushed again.
- **Live data guard:** `push-data` refuses a server whose Dữ liệu tổng or Sổ sửa chữa already has rows (spec §8: "máy chủ đã có dữ liệu thì công cụ từ chối"), unless `--continue` is given. Every write is repeatable, so `--continue` finishes an interrupted import without doubling anything. The admin's own logins and scans before the import do not count as live data.
- **What moves:**
  - Dữ liệu tổng: the backup first, then the current list, both signed on the admin PC.
  - `may-cho-duyet.csv`, `may-bo-qua.csv`, `danh-sach-bi-xoa.csv` with their own dates; `so-sua-chua.csv`.
  - The sổ máy quét, built from the old logs first when the folder never built it.
  - The logs under `<root>\logs`, with their original user names.
- **Not moved:** `DuLieu` (`push-server` already does it), the per-machine `%ProgramData%` scan caches, logs in each client's local fallback folder.
- **The folder vault is only read.**

## Global Constraints

- Everything in the Global Constraints of Plans 2a–2d still holds: Vietnamese strings in `Strings.*`, `Dự án 1` test paths, `ConfigureAwait(false)` in Core, portable mode unchanged, no new packages, commit trailer, existing assertions unchanged.
- Import routes: admin only (403 otherwise), at most 500 items per call (`MachineEndpoints.MaxBatch`), the same size checks as the routes they mirror (`MaxScanBytes`, `MaxScanList`, log entry checks of `LogEndpoints`).
- New strings (exact):
  - `Strings.ServerHasData = "Máy chủ đã có Dữ liệu tổng hoặc Sổ sửa chữa. Chỉ nhập vào máy chủ còn trống; nếu lần nhập trước bị dừng giữa chừng, chạy lại với --continue."`
  - `Strings.ImportDone = "Đã nhập: Dữ liệu tổng {0} máy (bản sao lưu {1}), chờ duyệt {2}, bỏ qua {3}, đã xóa {4}, sổ sửa chữa {5}, sổ máy quét {6}, nhật ký {7}."`
  - `Strings.ImportMasterBroken = "Dữ liệu tổng trong kho cũ không đọc được (sai chữ ký). Hãy khôi phục bản sao lưu trong Danh sách máy của kho cũ rồi nhập lại."`
- The guide is Vietnamese, plain words, for the user (a centre IT admin who is new to servers); exact commands in code blocks; every path quoted.

## Review Focus

1. **A broken line in an old CSV** (hand-edited in Excel, an odd encoding): that row is skipped and counted, the import goes on. → `Csv_rows_that_cannot_be_read_are_skipped_and_counted` in Task 2.
2. **The old Dữ liệu tổng fails its signature**: nothing is uploaded at all and the message says how to repair it. → `A_broken_master_stops_the_import_before_anything_is_sent` in Task 2.
3. **Many years of logs** (tens of thousands of lines): sent in batches of at most 500 without loading the whole history into memory at once. → `Logs_go_in_batches_and_keep_their_user_names` in Task 2.
4. **Interrupted import, then `--continue`**: the end state has each row exactly once. → `Continue_after_an_interruption_doubles_nothing` in Task 2.
5. **The admin scanned its own PC before importing** (a scan-book line already on the server): it does not block the import, and the same line from the folder is not doubled. → `Duplicate_rows_are_ignored` in Task 1.

---

### Task 1: Server — repeatable import writes

**Files:**
- Create: `src/Installer.Server/Admin/ImportEndpoints.cs`
- Modify: `src/Installer.Server/Machines/MachineEndpoints.cs` (ignored and removed inserts skip an exact duplicate row), `src/Installer.Server/Data/ServerDb.cs` (only if an index is needed for the duplicate checks), `src/Installer.Server/Program.cs` (map the routes)
- Test: `tests/Installer.Server.Tests/ImportTests.cs`

**Interfaces:**
- Produces:
  - `GET /api/admin/import/live` (Admin) → `{ "master": int, "repairs": int }`.
  - `POST /api/admin/import/logs` (Admin), body `LogUpload[]`: like `/api/logs`, but keeps `Entry.Username` (non-blank, at most 64 chars, else 400). `INSERT OR IGNORE` by id → `{ "accepted": int }`.
  - `POST /api/admin/import/scanbook` (Admin), body `ScanBookEntry[]`: keeps `User`; skips a row whose serialized JSON already exists → `{ "accepted": int }`.
  - `POST /api/machines/ignored` and `/api/machines/removed`: an exact duplicate (same ids/at, or same at/json) is skipped; behaviour otherwise unchanged.

- [ ] **Step 1: Write the failing tests:**
  - `Only_the_admin_may_import` (Centre, Unit, Guest → 403 on all three routes)
  - `Imported_logs_keep_their_user_names_and_a_resend_adds_nothing`
  - `Imported_scanbook_lines_keep_their_user` 
  - `Duplicate_rows_are_ignored` (Review Focus 5: a scan-book line posted by the admin's own session, then the same content imported; ignored/removed posted twice → one row each)
  - `Live_counts_master_and_repairs_only` (logs and scan-book lines present → still 0/0)
  - `Oversized_or_malformed_batches_are_refused` (501 items, a null item, a blank user name → 400)
- [ ] **Step 2: Run** `dotnet test tests/Installer.Server.Tests --filter ImportTests`. Expected: FAIL.
- [ ] **Step 3: Implement.** Reuse the checks and helpers of `MachineEndpoints` and `LogEndpoints` (move shared bits to one place rather than copying them).
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(server): admin import routes that keep user names, and repeatable queue writes`

---

### Task 2: `DataPush` and `push-data`

**Files:**
- Create: `src/Installer.Core/Server/DataPush.cs`
- Modify: `src/Installer.Core/Server/ServerClient.cs` (the three import calls, bounded like the others), `src/Installer.Core/Strings.cs`, `src/Installer.Packager/Program.cs` (command `push-data`, usage line, hint printed at the end of `push-server`)
- Test: `tests/Installer.Server.Tests/DataPushTests.cs`

**Interfaces:**
- Consumes: Task 1 routes; `FileMachineData`, `EncryptedLog.ReadAll`, `MasterDb` (backup), `MasterSigner`/`ServerMachineData.SaveMaster` for signing.
- Produces:
  - `public sealed record DataPushReport(int Master, int MasterBackup, int Pending, int Ignored, int Removed, int Repairs, int ScanBook, int Logs, int SkippedRows)`
  - `public static Task<DataPushReport> DataPush.RunAsync(VaultSession old, string root, ServerClient admin, bool continueImport, IProgress<string>? progress, CancellationToken ct)`
  - Packager: `SecureInstaller.Packager push-data <root> --server <địa chỉ> [--port 8443] --pin <b64> --user <admin kho cũ> --server-user <admin máy chủ> [--continue]`, signing in to the server the same way as `push-server`; prints `Strings.ImportDone`.
- Order inside `RunAsync`:
  1. Read everything from the folder first (master and its backup, CSVs, repairs, scan book, logs as a lazy sequence). A `MasterTamperedException` → `UserMessageException(Strings.ImportMasterBroken)` before any network write.
  2. `GET /api/admin/import/live`: non-zero and not `continueImport` → `UserMessageException(Strings.ServerHasData)`.
  3. Send logs, scan book, ignored, removed, pending, repairs, in batches of at most 500.
  4. Dữ liệu tổng last: the backup (when the folder has one), then the current list, so the server keeps the old list as its backup.
- Logs: a deterministic id per entry (hex SHA-256 of its `Json.Options` bytes), so a resend is ignored. Pending keeps `At`, `Source` and `Edited`; repairs go one by one through `UpsertRepairAsync` (an upsert by id).

- [ ] **Step 1: Write the failing tests** (TestServer, a folder vault under `Dự án 1` pushed with `VaultPush` first, then filled with master + backup, the three CSVs, repairs, a scan book and logs of two users):
  - `Everything_moves_and_the_report_counts_it`
  - `A_broken_master_stops_the_import_before_anything_is_sent` (Review Focus 2)
  - `Csv_rows_that_cannot_be_read_are_skipped_and_counted` (Review Focus 1)
  - `Logs_go_in_batches_and_keep_their_user_names` (Review Focus 3: 1 201 log lines → 3 calls; user names unchanged on the server)
  - `A_server_with_data_is_refused_unless_continue` 
  - `Continue_after_an_interruption_doubles_nothing` (Review Focus 4: a handler that fails the repairs step once; rerun with `continueImport: true`; every count equals the folder's)
  - `The_server_keeps_the_old_master_as_its_backup`
  - `The_folder_vault_is_not_changed` (file hashes before = after)
- [ ] **Step 2: Run** `dotnet test tests/Installer.Server.Tests --filter DataPushTests`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat: push-data moves Dữ liệu tổng, the queues, Sổ sửa chữa, the sổ máy quét and the logs onto the server`

---

### Task 3: The server guide, the VM checklist, CLAUDE.md

**Files:**
- Create: `docs/HUONG-DAN-MAY-CHU.md`, `docs/e2e-server-checklist.md`
- Modify: `CLAUDE.md` (project status, Commands: build-server / install-server / push-server / push-data / client-config), `docs/superpowers/backlog-server-2d.md` (mark the guide items as written)

**Content of `docs/HUONG-DAN-MAY-CHU.md`** (Vietnamese, numbered steps, every command in a code block; check each command against the scripts and the CLI it names before writing it):
1. **Chuẩn bị máy chủ:** the Windows Server VM on Proxmox (4 vCPU, 8 GB, a separate data disk, fixed IP, RDP, Windows Update, a clean snapshot); the name or address clients will use.
2. **Đóng gói và cài máy chủ:** `build/build-server.ps1 -Out …` on the build PC; copy the folder; `install-server.ps1 -DataDir … -Port 8443 -Admin admin -Address …` as administrator; the pin it prints; the firewall rule; the service; never put DataDir under `%ProgramData%\SecureInstaller`.
3. **Đưa kho lên:** `push-server` (with `--out-passwords`, what to do with that file, a re-run needs a new file name), then `push-data`, then `Installer.Server.exe client-config --out server.json`.
4. **Thư mục cho máy trạm (USB):** `build/build-portable.ps1 -Out … -Version x.y.z`, copy `server.json` into the `SecureInstaller` folder; first run installs to `C:\Program Files\SecureInstaller` with shortcuts; an older folder never downgrades.
5. **Tài khoản:** one admin; Cán bộ trung tâm / Cán bộ đơn vị / Khách; "Tạo tài khoản cho các đơn vị" with one shared first password, changed at first login; guest switch; Gỡ khóa.
6. **Phát hành bản SecureInstaller mới:** raise `-Version` every time, the release zip contents and refusals, the admin PC's self-check, test the exact zip on a VM first, versions only go up.
7. **Đổi địa chỉ máy chủ, đổi chứng chỉ.**
8. **Sao lưu và khôi phục:** what to back up (DataDir, the certificate, `appsettings.json`, `server.json`); after restoring an older backup clients show CatalogRolledBack: the recovery steps; floors per signing key.
9. **Khi có sự cố:** where reasons are logged (`crash.log` of the admin profile, the server log), a stuck half-done update, a machine that will not update (another window open, a held lock), offline logs (5000, same account).
10. **Bảng tra nhanh:** every command with one line each.

**Content of `docs/e2e-server-checklist.md`:** the VM gate of `backlog-server-2d.md` as tickable steps with the expected result of each: fresh install from USB; login of each role; install a package as Centre, Unit, Guest; publish a release and see a client update; kill the update during the apply and restart; offline install then logs arriving; a refused and a 90 MB upload; address list change; restore an older server backup and recover; `push-data` on a copy of a real folder vault.

- [ ] **Step 1: Write both documents.** Every command, switch, path and message must exist in the code (grep it); none is invented.
- [ ] **Step 2: Review against the backlogs:** every "For the server guide" / "Guide:" line of `backlog-server-2c.md` and `backlog-server-2d.md` appears in the guide; list any left out on purpose in the commit message.
- [ ] **Step 3: Update CLAUDE.md** (status: Plan 2 done on `feat/server-2a`, the VM gate still open; Commands).
- [ ] **Step 4: Commit** — `docs: server install and import guide, VM checklist, CLAUDE.md`
