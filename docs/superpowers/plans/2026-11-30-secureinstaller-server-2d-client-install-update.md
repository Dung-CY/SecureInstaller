# SecureInstaller Server — Plan 2d: Client install, self-update, anti-rollback, offline logs — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** In server mode SecureInstaller does four new things:
- it installs itself to `C:\Program Files\SecureInstaller` on first run;
- it updates itself from the server before anyone logs in;
- it refuses older catalogs, older server lists and older app builds than it has already seen;
- it keeps install logs written while the network is down and sends them later.

The admin uploads new app builds and edits the server address list from Quản trị.

**Architecture:**
- **Pieces:**
  - a small `ClientInstall` in Core (copy, shortcuts, relaunch);
  - an `AppRelease` signed manifest plus a server store for app builds;
  - a signed `server.json` with a version;
  - one DPAPI-protected `ClientState` file in `%ProgramData%\SecureInstaller` that remembers the highest versions seen and holds the unsent-log queue.
- **Updating:** the running exe never overwrites itself. It copies itself to a temp folder and starts that copy with `--apply-update`; the copy waits for the old process to exit, replaces the files and relaunches.

**Tech Stack:** as Plans 2a–2c. No new packages (shortcuts through the `WScript.Shell` COM object via `dynamic`).

**Spec:** `docs/superpowers/specs/2026-11-29-secureinstaller-server-design.md` (§5.2 connection and addresses, §5.6 install and self-update, §5.3 anti-rollback, §11 item 1 stays later). It builds on Plans 2a–2c; the 2a roadmap row 2d plus the two items moved from 2c (app-version upload, `server.json` editing). Branch: `feat/server-2a`.

## Scope decisions (made while planning)

- **Background agent / scheduled task stays out** (user: decide later; spec §11.1). Updates happen when the app is opened.
- **Folder (portable) mode never installs or updates itself.** No `server.json` next to the exe = today's behaviour, unchanged.
- **One admin** (user decision): only the admin signs app releases and `server.json`.

## Amendment 2026-12-02 (pre-flight review) — overrides the text below

- **Order:** 1, 2, 4, 3, 5, 6. Task 3 needs `ClientState` from Task 4.
- **Task 1 never downgrades:** when the installed exe is the same version or newer (`FileVersionInfo.ProductVersion`, `VersionComparer.Compare`), nothing is copied and the installed copy is started. `CopyProgram` never replaces an existing `server.json` (Task 4 keeps it current).
- **Task 3, no folder rename:** between two renames a power cut would leave no program at the shortcut's path, and the update zip has no `tools\BCU`, so a folder swap would delete it. `SelfUpdate.Apply(stagedDir, installDir)` instead:
  1. copies every staged file next to its target as `<name>.new` (the old program stays whole);
  2. then replaces each target by an atomic move, the exe last. `tools\BCU`, `server.json` and files not in the release stay.
  - A marker file `pending` (holding the version) is in the staged folder from step 1 until step 2 has finished. A start that finds it applies again. Leftover `*.new` files without a marker are deleted.
  - The process that applies is the **staged new exe itself** (already verified against the admin signature), started with `--apply-update <stagedDir> <installDir> <pid>` from `%ProgramData%\SecureInstaller\update\<version>` (`SecureDirectory.CreateProtected`). Nothing is copied into the user's temp folder.
  - Review Focus 1's test becomes `Apply_interrupted_between_files_is_finished_on_the_next_start_and_keeps_BCU_and_server_json`.
- **Task 4, floors belong to one vault:** `ClientState` stores the floors together with the signing public key of `server.json`. Another key (a new server set up from scratch and installed by hand) starts from empty floors.
- **Zip safety:** the release zip is unpacked with the same zip-slip check as packages, and only after the SHA-256 and the signature passed.

## Global Constraints

- Everything in the Global Constraints of Plans 2a–2c still holds.
- **Install location:** `C:\Program Files\SecureInstaller` = `Path.Combine(Environment.GetFolderPath(SpecialFolder.ProgramFiles), "SecureInstaller")`.
  - Copied: the program files, `tools\` (BCU, Packager) and `server.json`.
  - Never copied: a vault, logs or `DuLieu`.
  - Shortcuts: Desktop (all users) and Start Menu (all users), both named "SecureInstaller".
  - The app runs elevated already (requireAdministrator).
- **App version** = the exe's `AssemblyInformationalVersion`. `build-portable.ps1 -Version x.y.z` stamps it (default `3.3.0`).
- **`AppRelease(string Version, string Sha256, long Size, DateTimeOffset At)`**, signed by the admin key over its `Json.Options` bytes, travels as `{ json, sigB64 }`. The package is a zip of the published program folder, without `tools\BCU` (same rule as the update zip).
- **`server.json` v2** = `{ config: ServerConfig + "version": int, sigB64 }`, signed by the admin key over the config JSON bytes.
  - A v1 file (no signature) is accepted only as the installed starting point.
  - Any replacement must be signed by the key in the installed file and have a higher version.
- **Anti-rollback** (`ClientState`, DPAPI LocalMachine, `%ProgramData%\SecureInstaller\client-state.dat`, folder protected with `SecureDirectory.CreateProtected`):
  - it keeps the highest catalog version, `server.json` version and app version seen;
  - an older catalog → `VaultTamperedException(Strings.VaultTampered)`;
  - an older `server.json` or app release → ignored and logged;
  - a damaged state file is rebuilt empty (the next values become the floor).
- **Offline logs:** log entries that cannot be sent go into `ClientState.UnsentLogs` (max 5000, oldest dropped first with a log line). They are sent at the next successful login, deduplicated by entry id on the server (2a).
- **New strings:**
  - `Strings.Installing = "Đang cài SecureInstaller vào máy…"`
  - `Strings.Updating = "Đang cập nhật SecureInstaller lên bản {0}…"`
  - `Strings.WaitingForNetwork = "Chờ mạng…"`
  - `Strings.UpdateFailed = "Không cập nhật được SecureInstaller: {0}. Hãy thử lại hoặc báo quản trị."`
- **UI changes need mockup + .png approval first:** the Quản trị "Máy chủ" tab (Task 5) and the update/installing screens (Task 3).

## Review Focus

1. **Power cut or kill during an update's file replacement.** The next start finds a complete old or new program: the updater writes into `<install>.new`, then swaps folders by rename, keeping `<install>.old` until the new one starts. → test in Task 3.
2. **The server serves an older catalog or `server.json` after a restore from backup.** Clients refuse it with a clear message instead of rolling back package rules. → tests in Task 4.
3. **The first run from a path with spaces and Vietnamese characters** (e.g. `D:\Phần mềm\SecureInstaller`). The install copy and shortcuts work. → test in Task 1.
4. **An app release whose zip was replaced on the server's disk.** The SHA-256 or the signature fails; the client keeps running the old version and shows `Strings.UpdateFailed`. → test in Task 3.
5. **The network drops for a day on a machine that installed offline.** Its logs reach the server once, after the next login. → test in Task 6.

---

### Task 1: First-run install to Program Files

**Files:**
- Create: `src/Installer.Core/Platform/ClientInstall.cs`
- Modify: `src/Installer.App/App.xaml.cs` (startup: server mode and not running from the install folder → install, start the installed exe, exit)
- Test: `tests/Installer.Core.Tests/Platform/ClientInstallTests.cs`

**Interfaces:**
- Produces:
  - `public static class ClientInstall`:
    - `public static bool IsInstalledCopy(string exeDir, string installDir)`
    - `public static void CopyProgram(string fromDir, string toDir)`: copies everything except `vault\`, `logs\`, `DuLieu\`, `*.part`; overwrites; creates `toDir` protected.
    - `public static void CreateShortcuts(string exePath)`: Desktop + Start Menu (common); never throws (logs failures).
  - `App.OnStartup` order (server mode only): `IsInstalledCopy`? continue : (`CopyProgram`, `CreateShortcuts`, start installed exe with the same args, `Shutdown`).
  - The window shows `Strings.Installing` while copying (Task 3's screen).

- [ ] **Step 1: Write the failing tests:**
  - `Copies_program_and_tools_but_never_vault_logs_or_DuLieu` (from a `Dự án 1\SecureInstaller` folder)
  - `Second_copy_overwrites_changed_files`
  - `IsInstalledCopy_compares_full_paths_case_insensitively`
- [ ] **Step 2: Run** `dotnet test tests/Installer.Core.Tests --filter ClientInstallTests`. Expected: FAIL.
- [ ] **Step 3: Implement.** Shortcuts through `Type.GetTypeFromProgID("WScript.Shell")` + `dynamic`, in a try/catch.
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat: SecureInstaller installs itself to Program Files on first run in server mode`

---

### Task 2: Server — app releases and the signed server list

**Files:**
- Create: `src/Installer.Server/Admin/AppReleaseEndpoints.cs`, `src/Installer.Core/Server/AppRelease.cs` (record, `Sign`, `Open` using `CatalogSigner`)
- Modify: `src/Installer.Server/Data/ServerDb.cs` (table `releases(version TEXT PRIMARY KEY, json TEXT, sig TEXT)`, `settings.server_config`), `src/Installer.Core/Server/Contracts.cs`
- Test: `tests/Installer.Server.Tests/AppReleaseTests.cs`

**Interfaces:**
- Produces:
  - `PUT /api/admin/app?json=&sig=` (Admin): zip body, streamed to `<DataDir>\app\<version>.zip`, SHA-256 checked against the signed manifest. The signature is verified with the vault key, and the version must be higher than the latest. 400/409 otherwise.
  - `GET /api/app/latest`: any session and also **unauthenticated** (the update runs before login) → `{ json, sigB64 }` or 404.
  - `GET /api/app/package/{version}`: unauthenticated, Range supported, same download slot limit as blobs.
  - `PUT /api/admin/server-config` (Admin, signed v2 body, higher version) and `GET /api/server-config` (unauthenticated).

- [ ] **Step 1: Write the failing tests:**
  - `Admin_uploads_a_signed_release_and_anyone_reads_latest`
  - `Release_with_wrong_sha_or_signature_or_old_version_is_refused`
  - `Package_download_supports_range`
  - `Server_config_needs_signature_and_a_higher_version`
  - `Non_admin_cannot_upload`
- [ ] **Step 2: Run** `dotnet test tests/Installer.Server.Tests --filter AppReleaseTests`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(server): signed app releases and a signed, versioned server list`

---

### Task 3: Self-update before login

**Files:**
- Create: `src/Installer.Core/Platform/SelfUpdate.cs`, `src/Installer.App/ViewModels/StartupViewModel.cs`, `src/Installer.App/Views/StartupView.xaml` (+ .cs)
- Modify: `src/Installer.App/App.xaml.cs` (`--apply-update <stagedDir> <installDir> <pid>` mode; before login in server mode: check and update), `src/Installer.App/AppServices.cs`, `build/build-portable.ps1` (`-Version`)
- Test: `tests/Installer.Core.Tests/Platform/SelfUpdateTests.cs`, `tests/Installer.App.Tests/StartupViewModelTests.cs`

**Interfaces:**
- Produces:
  - `SelfUpdate.CheckAsync(ServerClient anonymous, string currentVersion, byte[] signingPublicSpki, ClientState state) -> AppRelease?` (newer, verified, not below `state.AppVersion`)
  - `SelfUpdate.StageAsync(…) -> string stagedDir` (download with `ResumableDownload`, verify SHA, extract into `%ProgramData%\SecureInstaller\update\<version>`)
  - `SelfUpdate.Apply(string stagedDir, string installDir)`: copy to `installDir + ".new"`, rename `installDir` → `.old`, `.new` → `installDir`; the next successful start deletes `.old`; a start that finds `.new` without `installDir` finishes the swap (Review Focus 1).
  - `StartupViewModel`: shows `Strings.Installing` / `Strings.Updating` / `Strings.UpdateFailed` and a "Tiếp tục với bản hiện tại" button on failure.
  - Version comparison uses `VersionComparer.Compare`.
- UI: the startup screen is new. **Mockup + .png approval first** (one centred card, progress bar, the strings above).

**Approved design (2026-12-02, shot 231):** one centred white card, 400 px wide: logo, bold title, 8 px rounded bar, muted note line. Server mode only.
- Installing: `Strings.Installing`, bar, note in the user's wording (2026-12-03): "Chương trình đang được cài đặt, vui lòng chờ trong giây lát…".
- Updating: `Strings.Updating`, bar, note "Đã tải 62 / 89 MB"; while the zip is checked and unpacked the bar only moves and the note is empty.
- Failure: title "Không cập nhật được SecureInstaller", the reason, buttons "Thử lại" (primary) and "Dùng bản hiện tại" (secondary), equal widths.
- Checking (not in shot 231; real shot 244, user approval open): title "SecureInstaller", moving bar, no note. At most 12 s, then the login opens.
- Second click while files are replaced (string `UpdatingNow`, approval open): "Đang cập nhật SecureInstaller…", moving bar, for 3 s.

- [ ] **Step 1: Write the failing tests:**
  - `Newer_signed_release_is_offered_and_older_or_equal_is_not`
  - `Tampered_zip_fails_sha_and_keeps_the_old_version` (Review Focus 4)
  - `Apply_interrupted_after_rename_finishes_on_next_start` (Review Focus 1: simulate by leaving `.new` + `.old`)
  - `Startup_failure_offers_continue_with_current_version`
- [ ] **Step 2: Run** the filters. Expected: FAIL.
- [ ] **Step 3: Mockup** of the startup card shown to the user. Wait for approval.
- [ ] **Step 4: Implement** as approved.
- [ ] **Step 5: Run** `dotnet test`. Expected: PASS. Render the real screen for approval before any build.
- [ ] **Step 6: Commit** — `feat: SecureInstaller updates itself from the server before login, with a crash-safe folder swap`

---

### Task 4: `ClientState` — anti-rollback and the signed server list on the client

**Files:**
- Create: `src/Installer.Core/Server/ClientState.cs`
- Modify: `src/Installer.Core/Server/ServerConfig.cs` (v2 load/verify; `TryReplace(newSigned)`), `src/Installer.App/AppServices.cs` (after login: catalog version check, fetch `/api/server-config` and replace the local file when newer and valid)
- Test: `tests/Installer.Core.Tests/Server/ClientStateTests.cs`, `tests/Installer.Server.Tests/ServerConfigUpdateTests.cs`

**Interfaces:**
- Produces:
  - `ClientState.Load(string? dir = null)` (DPAPI LocalMachine; a damaged file → empty) with `int CatalogVersion`, `int ConfigVersion`, `string? AppVersion`, `List<LogUpload> UnsentLogs`, `Save()`.
  - `ServerConfig.Verify(string json, string sigB64, byte[] anchorSpki) -> ServerConfig`.
  - `ServerConfig.TryReplace(string dir, string json, string sigB64, byte[] anchorSpki, ClientState state) -> bool` (atomic write).

- [ ] **Step 1: Write the failing tests:**
  - `Older_catalog_than_seen_is_refused_as_tampered` (Review Focus 2)
  - `Newer_signed_server_config_replaces_the_file_and_older_is_ignored` (Review Focus 2)
  - `Server_config_signed_by_another_key_is_ignored`
  - `Damaged_state_file_starts_empty`
- [ ] **Step 2: Run** the filters. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat: clients refuse older catalogs, server lists and app builds; the server list updates itself when signed and newer`

---

### Task 5: Quản trị › Máy chủ — upload an app build, edit the address list

**Files:**
- Modify: `src/Installer.Core/Vault/IAdminBackend.cs` (+ server backend: `PublishAppRelease(string zipPath, string version)`, `ServerConfig? ReadServerConfig()`, `SaveServerConfig(List<string> addresses, int port)`; folder backend throws `NotSupportedException` and the tab is hidden), `src/Installer.App/ViewModels/AdminViewModel.cs`, `src/Installer.App/Views/AdminView.xaml` (new tab "Máy chủ", server mode only)
- Test: `tests/Installer.App.Tests/AdminViewModelTests.cs`, `tests/Installer.Server.Tests/ServerAdminBackendTests.cs`

**Interfaces:**
- **App build card:** "Bản SecureInstaller trên máy chủ: x.y.z", "Chọn gói cập nhật (.zip)…", a version box (pre-filled from the zip's exe version) and "Đưa lên máy chủ". It signs the `AppRelease` with the admin key.
- **Server address card:** the list of addresses, one per line, plus the port and "Lưu danh sách". It signs a v2 `server.json` with version + 1. The text "Các máy nhận danh sách mới ở lần đăng nhập sau." sits below.
- UI: new tab. **Mockup + .png approval first.**
- **Approved design (2026-12-02, shot 232):** `D:\SecureInstaller-3.1-anh-duyet\02-12\232-quan-tri-may-chu.png`. A last tab "Máy chủ" (server mode only) with two white cards of equal width:
  - "Bản SecureInstaller": the note, a blue band "Đang có trên máy chủ: x" + "đưa lên dd/MM/yyyy HH:mm" ("Chưa có bản nào trên máy chủ" when none), "Gói cập nhật (.zip)" with "Chọn file…", "Phiên bản" with its note, "Đưa lên máy chủ".
  - "Địa chỉ máy chủ": the note, one address per line from the top of the box, "Cổng", the note, "Lưu danh sách".
  - Both main buttons have the same width (200) at the bottom right of their card; "Chọn file…" is a secondary (white) button.

- [ ] **Step 1: Write the failing tests:**
  - `Publishing_a_release_signs_and_uploads_it`
  - `Saving_addresses_bumps_the_version_and_signs`
  - `Tab_hidden_in_folder_mode`
- [ ] **Step 2: Run** the filters. Expected: FAIL.
- [ ] **Step 3: Mockup** shown to the user. Wait for approval.
- [ ] **Step 4: Implement** as approved.
- [ ] **Step 5: Run** `dotnet test`. Expected: PASS. Render the real tab for approval.
- [ ] **Step 6: Commit** — `feat(app): Quản trị › Máy chủ publishes app builds and the server address list`

---

### Task 6: Offline log queue and "Chờ mạng"

**Files:**
- Modify: `src/Installer.Core/Server/ServerRepositorySource.cs` (unsent entries go to `ClientState.UnsentLogs`; flushed after login and after each successful send), `src/Installer.Core/Server/ResumableDownload.cs` (report a waiting state while retrying: `IProgress<long>` gains a companion `Action<bool>? waiting`), `src/Installer.App/ViewModels/QueueInstallViewModel.cs` (step text `Strings.WaitingForNetwork` while waiting)
- Test: `tests/Installer.Server.Tests/ServerRepositorySourceTests.cs`, `tests/Installer.Core.Tests/Server/ResumableDownloadTests.cs`, `tests/Installer.App.Tests/QueueInstallViewModelTests.cs`

**Interfaces:**
- `ServerRepositorySource(ServerClient, Catalog, string downloadDir, ClientState state)`
- `ResumableDownload.FetchAsync(…, Action<bool>? waiting = null)`

- [ ] **Step 1: Write the failing tests:**
  - `Logs_written_offline_survive_a_restart_and_reach_the_server_once` (Review Focus 5)
  - `Queue_is_capped_at_5000_dropping_the_oldest`
  - `Retrying_download_reports_waiting_then_clears_it`
  - `Queue_step_shows_cho_mang_while_waiting`
- [ ] **Step 2: Run** the filters. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat: logs written offline are kept and sent later; downloads show "Chờ mạng…" while waiting`
