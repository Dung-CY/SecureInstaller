# SecureInstaller Server — Plan 2a: Foundation (log in and install over the network) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Windows-service server that holds a vault pushed from an existing portable vault (catalog, packages, docs, DuLieu, accounts). The WPF app in server mode lets a Cán bộ trung tâm / Cán bộ đơn vị / Khách log in, scan, and install the packages their role may see, with resumable downloads.

**Architecture:**
- New `Installer.Server` (ASP.NET Core minimal API, Windows service, SQLite) reuses `Installer.Core` for crypto and the catalog model.
- The admin signs a catalog *header* (settings, units, SHA-256 of every key-less package entry). The server sends each role the signed header plus only the entries that role may see, and hands out per-package keys only for those.
- The client gets a `ServerRepositorySource : IRepositorySource`, so `InstallService` / `UninstallService` stay unchanged. `AppServices` gains a server-mode path built on a small `ClientSession`.

**Tech Stack:** .NET 8 (`net8.0-windows`), ASP.NET Core minimal APIs, `Microsoft.Data.Sqlite`, `Microsoft.Extensions.Hosting.WindowsServices`, xUnit + `Microsoft.AspNetCore.Mvc.Testing`, existing Konscious Argon2.

**Spec:** `docs/superpowers/specs/2026-11-29-secureinstaller-server-design.md` (Vietnamese; approved 29/11/2026).

## Roadmap: this plan is 2a of five

| Plan | Delivers (each leaves working, testable software) |
|---|---|
| **2a (this)** | Server + accounts/sessions/locks + signed role-filtered catalog + downloads with resume + keys + logs + push of an existing vault (catalog/packages/docs/DuLieu/accounts) + client server mode: log in, scan, install, uninstall, change password. Admin/machine/repair screens are hidden in server mode. |
| 2b | Shared data on the server: Dữ liệu tổng (signed blob), Chờ duyệt / Bỏ qua / Máy đã xóa, Sổ sửa chữa, sổ máy quét, log reading, live sessions. Danh sách máy, Duyệt máy, Sửa chữa, Tổng quan return for Admin/Centre. |
| 2c | Admin over the server: catalog editing and publish (VaultAdmin writing through the server), users with 4 roles, unit binding, bulk "Tạo tài khoản cho các đơn vị", forced first-login change, "Cán bộ đơn vị / Khách" columns (shot 140), guest toggle, app-version upload, `server.json` editing. |
| 2d | Client self-install to `C:\Program Files\SecureInstaller`, self-update before login, signed `server.json` with version, anti-rollback (client remembers the highest catalog / `server.json` / app version seen and refuses older), DPAPI offline log queue, "Chờ mạng". |
| 2e | Full one-shot import of the remaining data (Dữ liệu tổng, CSVs, scan book, logs), server install guide (Vietnamese), `docs/e2e-server-checklist.md`, CLAUDE.md update. |

## Global Constraints

- Every project targets `net8.0-windows`. The client stays self-contained `win-x64`; the program stays under 120 MB.
- All UI strings are Vietnamese and copied verbatim from this plan or the spec. Any new screen or changed XAML needs a mockup and approved .png screenshots **before** XAML is edited (CLAUDE.md, memory `ui-preview-before-build`).
- Every list has STT + a select-all box. Dialogs go through `Views.Dim.While`. Esc closes dialogs.
- **Roles:** `AccountRole { Admin, Centre, Unit, Guest }`. `UserRole.User` maps to `Centre`, `UserRole.Admin` maps to `Admin`.
- **Visibility:**
  - Admin sees every entry (it edits them).
  - Centre sees `!Hidden`.
  - Unit sees `!Hidden && ForUnit`.
  - Guest sees `!Hidden && ForGuest`.
- An Admin session never installs (no install UI). The server still hands Admin every key, and logs each key fetch.
- **Account lockout:** 5 wrong passwords lock for 15 minutes, counted per (username, machineId).
- **Sessions:** a random 32-byte token, expiring after 8 hours without a request.
- **Session lock:** one machine per account, Guest excepted. Heartbeat every 60 s; stale after 3 min. The same machineId (BIOS serial, else host name) may retake it.
- Package keys are held only in client memory for the running app; never written to disk.
- Downloads resume with HTTP Range into `%ProgramData%\SecureInstaller\download\<sha256>.part`. SHA-256 is checked before install.
- **Forbidden #1:** a Unit or Guest session asking for the key, blob, docs or DuLieu of a package it may not see gets **403**, and it is tested.
- Server unreachable at login means a clear error and a stop. No silent fallback to stale data.
- Default port **8443**. HTTPS uses a self-signed certificate; the client pins the SHA-256 of the certificate's SubjectPublicKeyInfo.
- Never execute downloaded installers in tests. Tests use Vietnamese and space paths where paths occur (`Dự án 1`).
- The portable (folder vault) mode keeps working; all existing tests keep passing.
- Commits end with the session's `Co-Authored-By` line.

## Review Focus

1. **Connection cut in the middle of a download, app still open.** The download resumes from the byte it reached, not from 0. A `.part` file whose finished SHA-256 is wrong is deleted, never installed. → test in Task 9.
2. **Two people typing the same unit account on different machines.** Wrong guesses on machine B do not lock the person on machine A. Once A is logged in, B gets "đang mở trên máy …". → tests in Task 3.
3. **A package that has been hidden or un-ticked for Khách after a client fetched the catalog.** A later key or blob request is refused (403), because the check uses the current catalog, not what the client saw. → test in Task 5.
4. **The server serves a catalog whose entry was edited on its disk.** The client refuses the whole catalog (`VaultTamperedException`) instead of installing it. → test in Task 1 (verify) and Task 8 (client).
5. **Server unreachable or wrong certificate at login.** The login screen shows "Không kết nối được máy chủ…" with "Thử lại", and nothing else opens. → test in Task 10.

---

### Task 1: Shared contracts — roles, visibility, signed catalog header

**Files:**
- Create: `src/Installer.Core/Server/AccountRole.cs`
- Create: `src/Installer.Core/Server/CatalogHeader.cs`
- Modify: `src/Installer.Core/Model/Catalog.cs` (append `bool ForUnit = false, bool ForGuest = false` as the last two `PackageEntry` parameters)
- Test: `tests/Installer.Core.Tests/Server/CatalogHeaderTests.cs`

**Interfaces:**
- Produces:
  - `public enum AccountRole { Admin, Centre, Unit, Guest }`
  - `public static class PackageVisibility { public static bool Visible(PackageEntry p, AccountRole r); }`
  - `public sealed record CatalogHeader(int Version, DateTimeOffset UpdatedAt, Guid VaultId, KeywordScanConfig KeywordScan, List<CrackSignature> CrackSignatures, List<Bundle>? Bundles, bool DisableBitLocker, SecureBootPolicy? SecureBoot, bool DisableIpv6, List<string>? Units, Dictionary<string, string> EntryHashes)`. The key is `$"{id}|{version}"`; the value is lowercase hex SHA-256.
  - `public sealed record CatalogView(string HeaderJson, string HeaderSigB64, List<PackageEntry> Packages)`. Packages carry `KeyB64 = ""` and `DocsKeyB64 = null`.
  - `static class CatalogHeader`-style members on the record:
    - `public static PackageEntry StripKeys(PackageEntry e)`
    - `public static string EntryHash(PackageEntry e)`: SHA-256 of `JsonSerializer.SerializeToUtf8Bytes(StripKeys(e), Json.Options)`.
    - `public static CatalogHeader Build(Catalog c, Guid vaultId)`
    - `public static (string Json, string SigB64) Sign(CatalogHeader h, byte[] signingPrivatePkcs8)`
    - `public static CatalogView View(string headerJson, string sigB64, Catalog full, AccountRole role)`: filters with `PackageVisibility`; bundles keep only visible items and drop empty bundles.
    - `public static Catalog Open(CatalogView v, byte[] signingPublicSpki)`: verifies the signature and checks that every package hash is in `EntryHashes`. Throws `VaultTamperedException(Strings.VaultTampered)` otherwise. Returns a `Catalog` whose header fields come from the header.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Visibility_follows_role_and_flags()
{   var p = Pkg("a") with { ForUnit = true };
    Assert.True(PackageVisibility.Visible(p, AccountRole.Centre));
    Assert.True(PackageVisibility.Visible(p, AccountRole.Unit));
    Assert.False(PackageVisibility.Visible(p, AccountRole.Guest));
    Assert.False(PackageVisibility.Visible(p with { Hidden = true }, AccountRole.Centre));
    Assert.True(PackageVisibility.Visible(p with { Hidden = true }, AccountRole.Admin)); }

[Fact] public void A_signed_view_opens_for_its_role_and_never_carries_keys()
{   var (priv, pub) = CatalogSigner.NewKeyPair();
    var c = Catalog.Empty() with { Version = 7, Units = new() { "LamThao" }, Packages = new() { Pkg("a") with { ForGuest = true }, Pkg("b") } };
    var (json, sig) = CatalogHeader.Sign(CatalogHeader.Build(c, Guid.NewGuid()), priv);
    var v = CatalogHeader.View(json, sig, c, AccountRole.Guest);
    Assert.Equal(new[] { "a" }, v.Packages.Select(p => p.Id));
    Assert.Equal("", v.Packages[0].KeyB64);
    var opened = CatalogHeader.Open(v, pub);
    Assert.Equal(7, opened.Version);
    Assert.Equal(new[] { "LamThao" }, opened.Units); }

[Fact] public void An_entry_edited_after_signing_or_a_wrong_key_is_refused()
{   // edit one entry's SilentArgs in the view → VaultTamperedException; verify with another public key → VaultTamperedException
}

[Fact] public void Bundles_keep_only_visible_items() { /* bundle {a,b}, Guest sees a → bundle items == [a]; bundle {b} only → dropped */ }
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/Installer.Core.Tests --filter CatalogHeaderTests`
Expected: compile errors (types missing).

- [ ] **Step 3: Implement** `AccountRole.cs` and `CatalogHeader.cs` with the signatures above. Add the two `PackageEntry` parameters (defaults false, so existing catalogs read unchanged).

- [ ] **Step 4: Run the tests**

Run: `dotnet test tests/Installer.Core.Tests`
Expected: all pass (existing ones too).

- [ ] **Step 5: Commit** — `feat(core): account roles, package visibility and a signed catalog header for role-filtered views`

---

### Task 2: Server project, SQLite schema, Windows-service host

**Files:**
- Create: `src/Installer.Server/Installer.Server.csproj` (Sdk `Microsoft.NET.Sdk.Web`, `net8.0-windows`; refs `Installer.Core`; packages `Microsoft.Data.Sqlite` 8.0.*, `Microsoft.Extensions.Hosting.WindowsServices` 8.0.*)
- Create: `src/Installer.Server/Program.cs` (`public partial class Program` for tests; `UseWindowsService()`; Kestrel on `ServerOptions.Port` with the certificate from `ServerOptions.CertThumbprint` in `LocalMachine\My`; plain HTTP only when `ServerOptions.DevHttp` is true, used by tests)
- Create: `src/Installer.Server/ServerOptions.cs` (`DataDir`, `Port = 8443`, `CertThumbprint`, `MaxConcurrentDownloads = 20`, `DevHttp = false`; bound from `appsettings.json` section `SecureInstaller`)
- Create: `src/Installer.Server/Data/ServerDb.cs`
- Create: `tests/Installer.Server.Tests/Installer.Server.Tests.csproj` (xUnit, `Microsoft.AspNetCore.Mvc.Testing` 8.0.*), `tests/Installer.Server.Tests/TestServer.cs`
- Modify: `SecureInstaller.sln` (add both projects)
- Test: `tests/Installer.Server.Tests/ServerDbTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class ServerDb { public ServerDb(string dataDir); public SqliteConnection Open(); public void EnsureSchema(); }`. The file is `<DataDir>\secureinstaller.db` in WAL mode. Tables:
    - `accounts(username TEXT PRIMARY KEY COLLATE NOCASE, role INT, unit TEXT, pw_salt BLOB, pw_hash BLOB, must_change INT, wrapped_signing_key TEXT, signing_salt TEXT)`
    - `lockouts(username TEXT COLLATE NOCASE, machine_id TEXT, failed INT, locked_until TEXT, PRIMARY KEY(username, machine_id))`
    - `sessions(token TEXT PRIMARY KEY, username TEXT, role INT, unit TEXT, machine TEXT, machine_id TEXT, last_seen TEXT)`
    - `session_locks(username TEXT PRIMARY KEY COLLATE NOCASE, machine TEXT, machine_id TEXT, since TEXT, beat TEXT)`
    - `logs(id TEXT PRIMARY KEY, ts TEXT, username TEXT, json TEXT)`
    - `settings(key TEXT PRIMARY KEY, value TEXT)`
    - `EnsureSchema` is idempotent.
  - `GET /api/ping` → `{ "ok": true }`
  - `TestServer.Create(string dataDir)` in tests → `WebApplicationFactory<Program>` with `DevHttp=true` and `DataDir=dataDir`.

- [ ] **Step 1: Write the failing tests:**
  - `Schema_is_created_once_and_survives_a_second_call`: open, `EnsureSchema` twice, `accounts` exists.
  - `Ping_answers` through `TestServer.Create` under a temp dir named `Dự án 1`.
- [ ] **Step 2: Run** `dotnet test tests/Installer.Server.Tests`. Expected: FAIL (projects missing).
- [ ] **Step 3: Implement** the project, options, `ServerDb`, and `Program` with `/api/ping`.
- [ ] **Step 4: Run** `dotnet test`. Expected: all pass.
- [ ] **Step 5: Commit** — `feat(server): Installer.Server project — Windows service host, options, SQLite schema`

---

### Task 3: Accounts, login, lockout, sessions, session lock

**Files:**
- Create: `src/Installer.Server/Auth/Accounts.cs`, `src/Installer.Server/Auth/Sessions.cs`, `src/Installer.Server/Auth/AuthEndpoints.cs`
- Create: `src/Installer.Core/Server/Contracts.cs` (DTOs shared with the client)
- Modify: `src/Installer.Server/Program.cs` (map endpoints; an endpoint filter that resolves the `Authorization: Bearer <token>` session or returns 401)
- Test: `tests/Installer.Server.Tests/AuthTests.cs`

**Interfaces:**
- Produces (Core `Contracts.cs`):
  - `LoginRequest(string Username, string Password, string Machine, string MachineId)`
  - `GuestLoginRequest(string Machine, string MachineId)`
  - `LoginResponse(string Token, AccountRole Role, string? Unit, bool MustChangePassword)`
  - `LoginRefusal(string Code, string Message, DateTimeOffset? Until)`. Code is `"bad"`, `"locked"` or `"busy"`; `Message` uses `Strings.BadCredentials`, `Strings.AccountLocked` and `Strings.SessionBusy` formatted as today.
  - `ChangePasswordRequest(string Current, string Next)`
- Produces (server):
  - `Accounts.Create(string username, AccountRole role, string? unit, string password, bool mustChange)`
  - `Accounts.Verify(string username, string password, string machineId, DateTimeOffset now) -> AccountRow` (throws bad/locked)
  - `Sessions.Start(...) -> string token`
  - `Sessions.Resolve(token, now) -> SessionRow?`
- Endpoints:
  - `POST /api/login` → 200 `LoginResponse` | 401 `LoginRefusal{bad}` | 423 `{locked}` | 409 `{busy}`
  - `POST /api/login/guest` → 200 | 403 when guest is off (`settings.guest = "1"` turns it on)
  - `POST /api/logout`
  - `POST /api/heartbeat`
  - `POST /api/password` → 204 | 400 (current wrong)
- `Installer.Server.exe setup --data "<dir>" --admin <name>`: reads the password twice from stdin, creates the schema and the first Admin account (`mustChange=false`), and exits.
- Password hash: `KeyDerivation.DeriveKek(password, salt)`, compared with `CryptographicOperations.FixedTimeEquals`.

- [ ] **Step 1: Write the failing tests:**
  - `Right_password_gives_a_token_and_role`
  - `Five_wrong_passwords_lock_that_machine_for_15_minutes_only`: user `LamThao`, five wrong on `M-B` → 423 on `M-B`, right password on `M-A` → 200.
  - `Second_machine_is_refused_while_the_first_holds_the_lock_and_gets_in_after_3_minutes_without_heartbeat` (inject a clock via `TimeProvider` registered in DI)
  - `Same_machine_can_log_in_again`
  - `Guest_is_refused_when_off_and_never_locked_when_on`
  - `Expired_or_unknown_token_is_401` (8 h idle)
  - `Password_change_needs_the_current_password_and_clears_must_change`
- [ ] **Step 2: Run** `dotnet test tests/Installer.Server.Tests --filter AuthTests`. Expected: FAIL.
- [ ] **Step 3: Implement** with the signatures above. `TimeProvider` is injected so the tests control time.
- [ ] **Step 4: Run** `dotnet test tests/Installer.Server.Tests`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(server): accounts, login with per-machine lockout, 8 h sessions, one-machine session lock, guest, password change, setup command`

---

### Task 4: Vault storage on the server and admin upload endpoints

**Files:**
- Create: `src/Installer.Server/Vault/ServerVault.cs`, `src/Installer.Server/Vault/AdminUploadEndpoints.cs`
- Test: `tests/Installer.Server.Tests/AdminUploadTests.cs`

**Interfaces:**
- Produces:
  - `ServerVault(string dataDir)` with:
    - `Catalog? Full`
    - `string? HeaderJson`, `string? HeaderSigB64`
    - `byte[]? SigningPublicSpki`
    - `Guid? VaultId`
    - `string BlobPath(string blobFile)`, `string DocsDir(PackageEntry e)`, `string DataDir(string packageId)`
  - Catalog storage: `<DataDir>\vault\catalog.dat` holds the full catalog with keys, protected with `ProtectedData.Protect(..., DataProtectionScope.LocalMachine)`; `header.json` / `header.sig` sit beside it. `<DataDir>` gets an ACL of SYSTEM + Administrators only (reuse `SecureDirectory`).
- `Contracts.cs` adds `CatalogPush(string HeaderJson, string HeaderSigB64, string SigningPublicKeyB64, Catalog Full)` and `AccountPush(string Username, AccountRole Role, string? Unit, string Password, bool MustChange)`.
- Admin-only endpoints (other roles → 403):
  - `GET /api/admin/state` → `{ hasCatalog, vaultId }`
  - `PUT /api/admin/catalog` (`CatalogPush`):
    - the first push stores `SigningPublicKeyB64` and the VaultId;
    - later pushes must use the same key;
    - the header signature must verify, and `EntryHashes` must equal the hashes of `Full.Packages`, else 400;
    - the header `Version` must be greater than the stored one, else 409.
  - `PUT /api/admin/blobs/{blobFile}?sha256=` (streamed to a temp file, SHA-256 checked, then moved; `VaultStore.IsSafeFileName` enforced)
  - `PUT /api/admin/docs/{packageId}/{version}/{name}`
  - `PUT /api/admin/data/{packageId}/{**relativePath}` (zip-slip checked)
  - `POST /api/admin/accounts` (`AccountPush`, upsert)

- [ ] **Step 1: Write the failing tests:**
  - `Centre_cannot_upload`
  - `First_catalog_push_sets_the_signing_key_and_a_different_key_is_refused_later`
  - `A_header_whose_hashes_do_not_match_the_entries_is_refused`
  - `An_older_or_equal_version_is_refused`
  - `Blob_with_wrong_sha_is_not_kept`
  - `Data_path_escaping_the_package_folder_is_refused` (`..\x`)
  - `Catalog_file_on_disk_is_not_plain_json` (contains no package key string)
- [ ] **Step 2: Run** `dotnet test tests/Installer.Server.Tests --filter AdminUploadTests`. Expected: FAIL.
- [ ] **Step 3: Implement** `ServerVault` and the endpoints.
- [ ] **Step 4: Run** the tests. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(server): vault storage (DPAPI-protected catalog, blobs, docs, DuLieu) and admin upload endpoints with signature and version checks`

---

### Task 5: Role-filtered catalog, keys, blobs (Range), docs, DuLieu

**Files:**
- Create: `src/Installer.Server/Vault/ClientEndpoints.cs`
- Modify: `src/Installer.Core/Install/DataCopier.cs` (add `public static IReadOnlyList<string> RequiredFiles(string sourceDir, Model.DataCopy d, string? unit)`: the relative paths `Copy` would read, with the same errors)
- Test: `tests/Installer.Server.Tests/ClientEndpointTests.cs`, `tests/Installer.Core.Tests/Install/DataCopierRequiredFilesTests.cs`

**Interfaces:**
- Consumes: `CatalogHeader.View`, `PackageVisibility.Visible`, `ServerVault`.
- Produces (all need a session):
  - `GET /api/catalog` → `CatalogView` for the session role
  - `GET /api/packages/{id}/{version}/key` → `{ keyB64 }`
  - `GET /api/packages/{id}/{version}/docskey` → `{ keyB64 }`
  - `GET /api/packages/{id}/{version}/blob` → file with `Results.File(path, enableRangeProcessing: true)`; at most `MaxConcurrentDownloads` at once, extra ones get 503 + `Retry-After: 10`
  - `GET /api/packages/{id}/{version}/docs/{name}`
  - `GET /api/packages/{id}/data/files?unit=` → `string[]` (relative paths). The unit is the session's unit for Unit role, otherwise the query value.
  - `GET /api/packages/{id}/data/file?path=`. Only a path in that list for that unit is served.
  - Every package endpoint returns 403 when `!PackageVisibility.Visible(entry, role)` **against the current stored catalog**. Each key fetch writes a log row (`action = "key"`).

- [ ] **Step 1: Write the failing tests:**
  - `Guest_view_contains_only_guest_packages_and_no_keys`
  - `Unit_and_guest_get_403_for_key_blob_docs_and_data_of_a_package_they_cannot_see` (forbidden #1, a Theory over the five endpoints × two roles)
  - `Hiding_a_package_after_the_view_was_fetched_makes_its_key_403` (Review Focus 3: push v2 with `Hidden = true`, then request key)
  - `Blob_supports_range_requests` (`Range: bytes=10-` → 206, length = size − 10)
  - `Unit_account_gets_only_its_own_unit_file` (DuLieu `{DonVi} => cfg.ini`, files `LamThao.ini` and `UBND.ini`; unit LamThao asks with `unit=UBND` → list is `["LamThao.ini"]`)
  - `Star_line_lists_every_file`
- [ ] **Step 2: Run** the filters. Expected: FAIL.
- [ ] **Step 3: Implement** the endpoints and `DataCopier.RequiredFiles` (refactor `Copy` to use it so both stay in step).
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(server): role-filtered catalog, per-package keys, range downloads, docs and per-unit DuLieu — 403 for anything the role may not see`

---

### Task 6: Log upload

**Files:**
- Create: `src/Installer.Server/Logging/LogEndpoints.cs`
- Modify: `src/Installer.Core/Server/Contracts.cs` (`LogUpload(string Id, LogEntry Entry)`)
- Test: `tests/Installer.Server.Tests/LogTests.cs`

**Interfaces:**
- Produces: `POST /api/logs` with body `LogUpload[]` → `{ accepted }`. Insert-or-ignore by `Id`, so a re-sent batch is not duplicated. The username is taken from the session, never from the entry.

- [ ] **Step 1: Write the failing tests:**
  - `Same_batch_twice_is_stored_once`
  - `Username_comes_from_the_session` (entry says `"x"`, session is `"LamThao"`, the stored row is `"LamThao"`)
- [ ] **Step 2: Run** `dotnet test tests/Installer.Server.Tests --filter LogTests`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the tests. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(server): log upload, deduplicated by entry id`

---

### Task 7: Pinned HTTPS client and server configuration

**Files:**
- Create: `src/Installer.Core/Server/ServerConfig.cs`, `src/Installer.Core/Server/ServerClient.cs`
- Test: `tests/Installer.Server.Tests/ServerClientTests.cs` (against `TestServer`, using `factory.CreateDefaultClient()` passed into `ServerClient`)

**Interfaces:**
- Produces:
  - `public sealed record ServerConfig(List<string> Addresses, int Port, string PinSha256B64, Guid VaultId, string SigningPublicKeyB64)`. It is read from `server.json` next to the exe; `static ServerConfig? TryLoad(string dir)`. Version and signature come in plan 2d.
  - `public static class CertificatePin { public static bool Matches(X509Certificate2 cert, string pinSha256B64); }` (SHA-256 of `cert.PublicKey.ExportSubjectPublicKeyInfo()`)
  - `public sealed class ServerClient : IDisposable`:
    - `static ServerClient Connect(ServerConfig cfg)`: tries each address in order, `https://{addr}:{port}/api/ping`, 5 s timeout. The handler's `ServerCertificateCustomValidationCallback` returns `CertificatePin.Matches`. Throws `ServerUnreachableException`.
    - `internal ServerClient(HttpClient http)` for tests.
    - Methods: `LoginAsync`, `GuestLoginAsync`, `LogoutAsync`, `HeartbeatAsync`, `ChangePasswordAsync`, `GetCatalogAsync`, `GetKeyAsync(id, version)`, `GetDocsKeyAsync`, `OpenDocAsync`, `GetDataFilesAsync(id, unit)`, `DownloadDataFileAsync(id, path, Stream)`, `SendLogsAsync(LogUpload[])`.
    - `HttpClient Http { get; }` for downloads.
    - A refusal becomes `BadCredentialsException`, `AccountLockedException(until)` or `SessionBusyException(message)` (new, in `Vault/Exceptions.cs`); 403 becomes `UnauthorizedAccessException`.
- New `Strings`:
  - `ServerUnreachable = "Không kết nối được máy chủ. Kiểm tra mạng hoặc VPN rồi bấm Thử lại."`
  - `ServerCertMismatch = "Máy chủ không đúng chứng thư đã cấu hình — không kết nối."`

- [ ] **Step 1: Write the failing tests:**
  - `Pin_matches_only_the_same_public_key` (two `CertificateRequest` self-signed certs)
  - `Login_refusals_become_the_existing_exceptions`
  - `Connect_tries_the_next_address_when_the_first_does_not_answer` (unit-level: a fake `Func<string, Task<bool>>` probe)
- [ ] **Step 2: Run** `dotnet test tests/Installer.Server.Tests --filter ServerClientTests`. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the tests. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(core): server config, certificate pinning and the API client`

---

### Task 8: Push an existing portable vault to the server

**Files:**
- Create: `src/Installer.Core/Server/VaultPush.cs`
- Modify: `src/Installer.Packager/Program.cs` (command `push-server <root> --server <addr> --port 8443 --pin <b64> --user <admin> --server-user <serverAdmin> --temp-password <pw>`; passwords read from stdin)
- Test: `tests/Installer.Server.Tests/VaultPushTests.cs`

**Interfaces:**
- Consumes: `VaultSession` (an admin session of the old vault, so `SigningPrivateKey != null`), `ServerClient` (logged in as the server Admin), `CatalogHeader.Build/Sign`.
- Produces: `public static class VaultPush { public static Task<PushReport> RunAsync(VaultSession old, ServerClient admin, string tempPassword, IProgress<string>? progress, CancellationToken ct); }` with `record PushReport(int Packages, int Blobs, int Docs, int DataFiles, int Accounts)`.
  - Refuses when `GET /api/admin/state` says `hasCatalog`. Message: `"Máy chủ đã có kho — chỉ nhập vào máy chủ còn trống."`
  - Order: blobs → docs → DuLieu (`<root>\DuLieu\<id>\**`) → catalog → accounts.
  - Accounts: every user except the pushing admin is created with `tempPassword` and `MustChange = true`. `UserRole.Admin` becomes Admin and `UserRole.User` becomes Centre.
  - Never writes to the old vault.
  - Header version = old `Catalog.Version` (≥ 1).

- [ ] **Step 1: Write the failing tests:**
  - `Push_copies_packages_docs_data_and_accounts_and_a_centre_user_can_then_read_the_catalog`: build a portable vault in a temp dir `Dự án 1` with `VaultStore.Create` + `VaultAdmin.AddPackage` from `tests/.../TestData`, push, log in as the migrated user with the temp password → `MustChangePassword == true`, `GetCatalogAsync` opens with the vault's public key.
  - `Second_push_is_refused`
  - `Old_vault_files_are_unchanged` (hash every file before and after)
- [ ] **Step 2: Run** `dotnet test tests/Installer.Server.Tests --filter VaultPushTests`. Expected: FAIL.
- [ ] **Step 3: Implement** `VaultPush` and the Packager command.
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat: push an existing portable vault to an empty server (packages, docs, DuLieu, accounts with a temporary password)`

---

### Task 9: Resumable downloads and `ServerRepositorySource`

**Files:**
- Create: `src/Installer.Core/Server/ResumableDownload.cs`, `src/Installer.Core/Server/ServerRepositorySource.cs`, `src/Installer.Core/Platform/MachineKey.cs`
- Modify: `src/Installer.Core/Repository/IRepositorySource.cs` (default member `Task<string?> PrepareDataAsync(PackageEntry pkg, string? unit, CancellationToken ct) => Task.FromResult<string?>(null);`)
- Modify: `src/Installer.Core/Install/InstallService.cs:70-80` (when `PrepareDataAsync` returns a folder, copy DuLieu from it instead of `DataRoot`)
- Test: `tests/Installer.Core.Tests/Server/ResumableDownloadTests.cs`, `tests/Installer.Server.Tests/ServerRepositorySourceTests.cs`

**Interfaces:**
- Produces:
  - `public static class ResumableDownload { public static Task<string> FetchAsync(HttpClient http, string url, string partDir, string sha256Hex, long size, IProgress<long>? progress, CancellationToken ct); }`
    - Returns the path of the verified file `<partDir>\<sha>.done`.
    - Resumes from the `.part` length with `Range: bytes=n-`.
    - Retries a dropped stream up to 5 times with 2/4/8/16/30 s waits, cancellable.
    - A finished file with the wrong SHA is deleted and throws `PackageCorruptException`.
  - `public sealed class ServerRepositorySource : IRepositorySource`, ctor `(ServerClient client, Catalog catalog, string downloadDir)`:
    - `OpenPackageBlobAsync` = `FetchAsync`, then a `FileStream` that deletes the file on dispose;
    - keys from `GetKeyAsync`, cached in a `Dictionary` for the app's lifetime only;
    - `WriteLog` POSTs a `LogUpload` with a new GUID id; on failure it keeps the entry in an in-memory queue sent with the next log;
    - `PrepareDataAsync` downloads the listed files into a temp folder under `downloadDir` and returns it.
  - `public static class MachineKey { public static byte[] Get(string? dir = null); }`: 32 random bytes stored DPAPI-LocalMachine in `%ProgramData%\SecureInstaller\machine.key`, created on first use. Used for `LastScanCache` in server mode.

- [ ] **Step 1: Write the failing tests:**
  - `Cut_mid_stream_resumes_from_the_byte_reached`: a fake `HttpMessageHandler` serves 40% then throws `IOException`; on the second request it asserts `Range: bytes=<40%>-` and serves the rest; the result SHA matches.
  - `Wrong_sha_deletes_the_file_and_throws`
  - `Install_through_ServerRepositorySource_decrypts_the_pushed_package` (push a vault as in Task 8, then `InstallService` with a fake runner that records the extracted installer path; no real execution)
  - `Key_is_fetched_once_per_package_and_never_written_to_disk` (search `downloadDir` for the key bytes)
  - `MachineKey_is_stable_between_calls`
- [ ] **Step 2: Run** the filters. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS.
- [ ] **Step 5: Commit** — `feat(core): resumable verified downloads and ServerRepositorySource (keys in memory only, DuLieu fetched per unit)`

---

### Task 10: App server mode — log in, unit, scan, install

**Files:**
- Create: `src/Installer.App/ClientSession.cs`
- Modify: `src/Installer.App/AppServices.cs`, `src/Installer.App/ViewModels/LoginViewModel.cs`, `src/Installer.App/ViewModels/SessionSetupViewModel.cs`, `src/Installer.App/ViewModels/PackageListViewModel.cs` (nav items by role), `src/Installer.App/Views/LoginView.xaml`
- Test: `tests/Installer.App.Tests/ServerModeTests.cs`, extend `LoginViewModelTests`, `SessionSetupViewModelTests`

**Interfaces:**
- Consumes: `ServerClient`, `ServerConfig`, `ServerRepositorySource`, `CatalogHeader.Open`, `MachineKey`.
- Produces:
  - `public sealed record ClientSession(string Username, AccountRole Role, string? Unit, bool MustChangePassword, Catalog Catalog, Guid VaultId, IRepositorySource Repo, VaultSession? Vault)`.
    - `Vault` is non-null only in folder-vault mode; the existing admin, machine and repair paths read it.
    - Helpers `IsAdmin => Role == Admin` (folder mode: `Vault.IsAdmin`) and `IsGuest`.
  - `LoginViewModel`:
    - new ctor `(Func<string, string, ClientSession> signIn, Func<ClientSession>? guest, Action<ClientSession> onSuccess, Func<string?> connectError)`;
    - a `RetryCommand` that re-runs the connection check;
    - `Error` shows `Strings.ServerUnreachable` / `Strings.ServerCertMismatch`.
  - `SessionSetupViewModel`: new optional ctor parameter `string? lockedUnit`. When set, the unit box shows it read-only and Continue uses it.
  - `AppServices`:
    - server mode is on when `ServerConfig.TryLoad(AppContext.BaseDirectory)` is non-null;
    - `OnLoggedIn` / `ShowSetup` / `Scan` / `EnterInstall` / `ShowPackages` / `LogScan` take `ClientSession`;
    - in server mode `LastScanCache(cfg.VaultId, MachineKey.Get())`;
    - the scan-book line is skipped until 2b, and the log goes through `Repo.WriteLog`;
    - the heartbeat calls `HeartbeatAsync` every 60 s;
    - `MustChangePassword` opens `ChangePasswordViewModel` (via `ChangePasswordAsync`) before setup;
    - Admin in server mode lands on a notice page: `"Quản trị qua máy chủ sẽ có ở bản cập nhật sau (kế hoạch 2c)."`
  - Side panel in server mode for 2a: only "Cài phần mềm", "Báo cáo quét" and "Đổi mật khẩu" (not for Guest).
- UI: the login error with "Thử lại" and the locked unit field are XAML changes. **Before editing XAML:** render mockups, show the .png to the user, get approval, and record the approved design in this plan.

- [ ] **Step 1: Write the failing tests:**
  - `Unreachable_server_shows_the_message_and_retry_reconnects` (connectError returns the message, then null)
  - `Must_change_password_opens_the_change_screen_first`
  - `Unit_role_setup_locks_the_unit_to_the_account`
  - `Server_mode_nav_hides_admin_machines_repair_and_dashboard`
- [ ] **Step 2: Run** `dotnet test tests/Installer.App.Tests --filter ServerModeTests`. Expected: FAIL.
- [ ] **Step 3: Mockups** of the login error and the locked unit field (render harness as in earlier rounds), shown to the user. Wait for approval.
- [ ] **Step 4: Implement** the view models, `AppServices` and XAML as approved.
- [ ] **Step 5: Run** `dotnet test`. Expected: PASS. Render the real screens, show the .png to the user, and get approval before any test build.
- [ ] **Step 6: Commit** — `feat(app): server mode — pinned connection, login with lockout/busy/forced change, locked unit for unit accounts, install over the network`

---

### Task 11: Server build and install scripts

**Files:**
- Create: `build/build-server.ps1` (`dotnet publish src/Installer.Server -c Release -r win-x64 --self-contained -o <Out>`; copies `install-server.ps1`)
- Create: `build/install-server.ps1`. Parameters: `-DataDir "D:\SecureInstallerData" -Port 8443 -Admin admin -Address <ip-or-name>`. Run elevated on the server, it does in order:
  1. creates `DataDir` with an ACL of SYSTEM + Administrators;
  2. creates a self-signed certificate with `New-SelfSignedCertificate -DnsName <Address> -CertStoreLocation Cert:\LocalMachine\My -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(10)`;
  3. writes `appsettings.json` with `DataDir`, `Port` and `CertThumbprint`;
  4. runs `Installer.Server.exe setup` for the first admin;
  5. runs `New-Service SecureInstallerServer` (Automatic, LocalSystem) and starts it;
  6. adds `New-NetFirewallRule` TCP `Port` inbound;
  7. prints the pin (SHA-256 of the SPKI, Base64);
  8. writes `server.json` for clients (`Addresses = [Address]`, `Port`, `PinSha256B64`; `VaultId` and `SigningPublicKeyB64` are filled after the first push by `Installer.Server.exe client-config --out server.json`).
- Modify: `src/Installer.Server/Program.cs` (command `client-config --out <path>`)
- Test: `tests/Installer.Server.Tests/ClientConfigTests.cs` (`client-config` after a push writes the VaultId and public key matching `ServerVault`)

- [ ] **Step 1: Write the failing test** `Client_config_carries_the_vault_identity_after_a_push`.
- [ ] **Step 2: Run** it. Expected: FAIL.
- [ ] **Step 3: Implement** `client-config` and both scripts.
- [ ] **Step 4: Run** `dotnet test`. Expected: PASS. Run `powershell -File build/build-server.ps1 -Out D:\temp\si-server`; expect a folder with `Installer.Server.exe` and `install-server.ps1`.
- [ ] **Step 5: Commit** — `build: server publish and install scripts (service, certificate, firewall, client server.json)`
