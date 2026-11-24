# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project status

SecureInstaller — a Windows desktop app that scans a machine and silently installs approved software from an encrypted repository. Plan 1 (core + portable) is merged to `main` (2026-11-11). Plan 1.1 (UX, uninstall, bundles, automatic installer detection; Tasks 1–27 plus user feedback rounds) is merged to `main` (2026-11-13). Release 3.0 (addenda 6–9: repair log, unit list, install order, machine list, session lock, guest mode) is merged to `main` (2026-11-22). Next: Plan 2 (LAN server). Plan 1 decision log: `docs/superpowers/backlog-plan-1.1.md`.

- Spec (source of truth, Vietnamese): `docs/spec.md`, plus Plan 1.1 additions in `docs/spec-1.1.md`
- Plan 1 — Core + Portable mode, 20 tasks: `docs/superpowers/plans/2026-11-10-secureinstaller-portable.md`
- Plan 1.1: `docs/superpowers/plans/2026-11-11-secureinstaller-plan-1.1.md` (addenda 2 and 3 hold Tasks 20–27)
- Plan 2 — LAN server mode (spec requirements 10–13): not written yet; it must only add a `ServerRepositorySource` implementing `IRepositorySource`, not change Core.

The user communicates in Vietnamese; reply in Vietnamese. All UI strings are Vietnamese and fixed verbatim in the plan's **Global Constraints** (`Strings.*`, verdict/version labels) — copy them exactly.

## Environment

- Windows 11 LTSC (no winget). .NET SDK 8.0.428 is installed per-user at `%LOCALAPPDATA%\Microsoft\dotnet` and added to the user PATH. A runtime-only `dotnet` (from installing .NET Desktop Runtime) may come first on PATH and has no SDK — call `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe` by full path. The build script picks a dotnet that has an SDK by itself.
- **Must run on every Windows 10 and 11 edition** (Home, Pro, Enterprise, Education, LTSC) and version; see `docs/compatibility.md`. Edition/hardware-specific features (BitLocker, Secure Boot) must degrade gracefully, never crash. Build is self-contained `win-x64` (no .NET needed on target); x86 is not built and .NET 8 needs Win10 1607+.
- The repo lives at `D:\Claude Code\SecureInstaller` (parent folder has a space). Quote paths everywhere; several tests deliberately use Vietnamese/space paths such as `Dự án 1` because end users' paths may contain them.

## Commands

```
dotnet build
dotnet test                                              # all tests
dotnet test --filter PackageCryptoTests                  # one test class
dotnet test --filter "FullyQualifiedName~Fifth_failure"  # one test
dotnet test tests/Installer.App.Tests                    # ViewModel tests only
dotnet run --project src/Installer.App                   # triggers UAC (requireAdministrator)
powershell -ExecutionPolicy Bypass -File build/build-portable.ps1 -Out D:\temp\usb -InitVault -Admin admin [-WithDemo]
```

`-WithDemo` downloads the real installers listed in `samples/demo-installers.json` (pinned SHA-256, cached in the gitignored `samples/.cache/installers`) and adds 9 packages plus a bundle. Never execute downloaded installers in tests. Without `-InitVault` the script only republishes the exe and leaves an existing vault untouched. The 120 MB size budget covers the program only, not the vault.

Packager CLI (admin tooling): `SecureInstaller.Packager <init|add-package|update-package|remove-package|add-bundle|remove-bundle|add-user|remove-user|list|fingerprint|export-logs> <root> ... --user <admin>`.

## Architecture

- `src/Installer.Core` holds all logic; `Installer.App` (WPF, MVVM via CommunityToolkit.Mvvm) and `Installer.Packager` (CLI) are thin shells. All projects target `net8.0-windows`.
- **Every Windows data source sits behind an interface** (`IWmi`, `IRegistryReader`, `ISystemInfo`, `IConnectivityProbe`, `IInstallerRunner`) so scanners and installers are unit-tested with fakes in `tests/Installer.Core.Tests/Fakes`. Real MSI installs are verified only via `docs/e2e-checklist.md`.
- **Portable vault** (a folder next to the exe, runnable from USB, disc, or a copied folder — deliberately *not* bound to hardware):
  - One random Vault Key (VK) encrypts the catalog, logs, and nothing else directly; each package and its docs use their own key stored inside the (VK-encrypted) catalog, so Plan 2's server can hand out a single package key.
  - Key seam: `IRepositorySource.GetPackageKeyAsync` and `GetDocsKeyAsync` hand out one package's key, never VK.
  - VK is wrapped per user with Argon2id(password). Users and lockout counters live in plaintext `vault.meta` because they must be readable before login.
  - Catalog is signed with ECDSA P-256; the private key is wrapped only for admins. **Admin status = ability to unwrap the signing key**, never the `Role` field in `vault.meta`.
- Package file format (`.pkg.enc`): chunked AES-256-GCM with a last-chunk flag in AAD so truncated copies are detected — decryption must stream, never buffer whole installers.
- Install flow (`InstallService`): verify SHA-256 → decrypt into `TempWorkspace` (ACL-restricted `%ProgramData%\SecureInstaller\work\<guid>`, with no reparse-point ancestors) → unzip (cancellable per entry, zip-slip checked) → run installer → post-actions (only on Success/RebootRequired) → write the install marker → log → always delete the workspace in `finally`. The App runs several packages through a sequential queue with Cancel.
- Installer kind (`InstallerKindDetector`) is read from file bytes only, never by executing the file, and it picks the silent args. Kinds: MSI, Inno, NSIS, Burn, InstallShield, zip, script.
- Install marker: `HKLM\SOFTWARE\SecureInstaller\Installed\<id>` stores the Uninstall registry key, found by diffing the HKLM Uninstall keys before and after the install. Hidden `SystemComponent=1` entries are skipped. Detection and uninstall read HKLM only, never HKCU.
- Uninstall (`UninstallService`) tries these routes in order:
  1. explicit legacy spec;
  2. zip;
  3. msiexec by product code;
  4. `QuietUninstallString`;
  5. a command derived from `UninstallString` by installer kind.

  Script packages run their `uninstall_script` from a workspace. An uninstall counts as successful only once the targeted Uninstall key has disappeared.
- After login, `SessionSetupViewModel` asks for the unit (`ComputerName.NormalizeUnit`, e.g. `LamThao`/`UBND` — the typed capitals are kept, session only) and offers a computer rename (`SetComputerNameEx`; over 15 chars is warned, not refused). The machine's last scan is cached per vault in `%ProgramData%\SecureInstaller\last-scan-<vaultId>.enc` (VK-encrypted) and reused while the BIOS serial and host name match; "Quét lại" rescans. The setup screen is shown only on the first login on a machine: later logins reuse the cached unit (`AppServices.OnLoggedIn`) unless Secure Boot is required and still on, or the cached unit left the unit list.
- Unit list (`Catalog.Units`, admin tab "Đơn vị", `UnitList`: case-insensitive match, suggestions, CSV `STT | Đơn vị`, template `samples/mau-don-vi.xlsx`; deleting asks first). On the setup screen a listed unit snaps to the list's spelling; a unit outside the list blocks non-admins (admins may continue). An empty list disables every check.
- Post-login auto-fixes shown the same way as BitLocker (admin toggle in settings, applied once, reported on the setup screen): `Catalog.DisableBitLocker`, and `Catalog.DisableIpv6` (`Ipv6.Disable` sets `Tcpip6\Parameters\DisabledComponents=0xFF`, needs a reboot). Secure Boot is a gate, not an auto-fix (`SecureBootPolicy`).
- Admin "Danh sách máy" tab (`MachineSystemCompare`, `MasterStore`): one master list "Dữ liệu tổng" (`du-lieu-tong.csv` next to the exe, plain CSV) is both the comparison reference and a self-growing inventory. Each scanned machine (scan history, newest per machine) is keyed only by its 3 ids — BIOS serial / physical MAC / disk serial (`Canon` uppercases, strips `:`/`-`/spaces); a different unit is never a new machine: the move waits in Chờ duyệt (`PendingScan.FromUnit`, note "Chờ duyệt chuyển đơn vị: A → B", source "Chuyển từ A"); approving changes the unit (old row to `danh-sach-bi-xoa.csv`). Status: Có trên hệ thống / Chưa đầy đủ thông tin (missing any of the 3) / Chưa có trong hệ thống. Rules: on-system skipped (an empty Hãng is filled from the scan), incomplete replaces its matched row (old row appended to `danh-sach-bi-xoa.csv`; identical re-scans do not churn), **unknown never added automatically**: it waits in "Chờ duyệt" (`Result.New`, source "Quét", unit from the scan) together with unit moves, imported rows whose unit is not in the list (source "Nhập file") and machines typed by hand in Sổ sửa chữa (source "Sổ sửa chữa") — those two are kept in `may-cho-duyet.csv` (`MasterStore.AddPending/ReadPending/RemovePending`); "Xuất danh sách chờ (CSV)…" exports the grid; the admin ticks rows, fixes units (✓/⚠ check) and "Đưa … máy đã tích vào Dữ liệu tổng" (all ticked must be listed); "Bỏ khỏi danh sách chờ" writes scans to `may-bo-qua.csv` (hidden until scanned again). Machines are stored with Hãng (`SystemMachine.Maker`, from `HardwareInfo.Manufacturer`; master columns `STT | Đơn vị | Tên máy | Hãng | Thông tin máy tính`, removed log has Hãng last, repair records and exports carry it; files without it still read). Import (`STT | Đơn vị | Hãng | Thông tin máy tính`, Hãng optional, template `mau-day-du-lieu.xlsx`) merges into the master, units normalised/snapped to the list; export is filtered by status/unit. The Đơn vị tab shows each unit's machine count. The master is updated whenever the admin screen loads the history. Every account also files its own machine right after login (`MasterStore.Ensure` from `AppServices.EnterInstall`): never added when unknown (it waits for approval), unit/Hãng filled when the row has none, identifiers filled when the row has fewer than all 3; the unit is never overwritten there. A full scan matching a master row with fewer identifiers replaces it (note "Bổ sung thông tin từ lần quét"); importing a machine already in the master keeps the master row. Import skips rows with an empty "Thông tin máy tính" and merges the same machine listed twice in the file into the fuller row; the status reports every count.
- Sổ sửa chữa (`RepairViewModel`, `RepairStore` → `so-sua-chua.csv` next to the exe, plain CSV, merge-by-id on every save): every account except guests. One intake = one unit + shared info (date, receiver = the logged-in account, repairer, phone, note) + several machines, each with its own reason → one `RepairRecord` per machine; machines typed by hand wait in Chờ duyệt (`may-cho-duyet.csv`), not in Dữ liệu tổng. Once a unit is chosen, the machine search shows only that unit's machines and saving refuses a master machine of another unit (editing an old record is exempt). Overview: ticks/select-all, batch "Hoàn thành" with one return date and `PickedUpBy` ("Người nhận máy", anyone who takes the machines back), edit needs exactly one row; over 3 days is highlighted. History box looks up and exports.
- Passwords: admin › Người dùng — selecting a row fills the form (name locked), reset needs the password twice; a role change goes with a password reset (`VaultAdmin.SetPassword(user, pw, role)` wraps or drops the signing key; no self-demotion, at least one admin). Every non-guest account changes its own password from the main screen (`VaultStore.ChangeOwnPassword`, current password required; `ChangePasswordViewModel`).
- Session lock (`SessionLocks`, `<root>\sessions\<hash>.lock`): one account is open on one machine at a time. Checked after a correct password (`LoginViewModel` `admit`), heartbeat every minute, stale after 3 minutes (crash/power loss), the same machine (BIOS serial, else host name) can always retake it, released on app exit. Admin › Người dùng shows each account's live session with "Gỡ khóa". Never blocks a login when the folder cannot be written.
- Guest mode: `VaultMeta.GuestWrappedVkB64` holds VK wrapped with a key derived from the VaultId alone — no secret, so anyone who can read the folder can decrypt; that is the accepted trade-off. Admin toggles it in Người dùng; turning it off deletes the wrap. A guest never gets the signing key (never admin, cannot edit the vault), is not session-locked, and logs as "Khách".
- Scripts (pre/post/uninstall): their contents are stored in the catalog (`PackageEntry.Scripts`, filled in `PackageBuilder.ReadManifest` on every add/update path, max 64 KB each) so the editor shows them without decrypting the installer. Editor slots (`ScriptBox`) are locked once they have content until "Sửa"; older packages without stored content show a note and keep their file. A package may be only a script: pick a .ps1/.cmd/.bat as the installer, or leave the installer empty and fill exactly one pre/post script.
- `DuLieu\<package id>` next to the exe (plain, not in the vault): when a package has `Data` (an editor checkbox), the editor's "+ Chọn file…" copies picked files into `DuLieu\<id>` (created, always overwriting) and a preview shows the exact name each line writes; only the listed files are copied into `Data.TargetDir` after a successful install. A bare line is the name after copying: the unit's own file `DuLieu\<id>\<DonVi>.*` is copied under it (same as `{DonVi} => name`; several files of the unit = the one with the target's extension, else error); `tên trong DuLieu => tên khi chép` copies a fixed file. `{DonVi}` is the session unit; an extension written after `{DonVi}` is ignored. **Overwrite always happens, never a skip**: an existing file of the same name is replaced (read-only flag cleared; a locked file is an error naming that file). The name after `=>` is used exactly as typed, extension included, so the result never depends on Explorer hiding extensions.
- Main list (`PackageListViewModel.VisibleRows`): state filter with counts (Chưa cài / Cần cập nhật / Đã cài), not-installed and outdated first. `PackageEntry.Hidden` (admin "Hiện" box) keeps a package off the main screen and out of bundles; repacks and new versions inherit it.
- UI changes: show the user a mockup and get approval before editing XAML, then record the design in the plan doc. After coding, show the rendered .png screens and get approval before making any test build or release.
- MSI installs write a verbose log to `%ProgramData%\SecureInstaller\logs\msi` (kept only on failure); error 1603 retries once via `System32\msiexec.exe /i /qn /norestart`.
- Logging never throws and follows the writability of the `<root>\logs` folder itself (not the whole vault): on a shared server vault, many clients log straight to `<root>\logs` even when the vault root is read-only, so sharing the SecureInstaller folder is enough (no separate share for logs). Only a write failure switches that client to `%ProgramData%\SecureInstaller\logs`, synced back on the next writable login.
- Crack detection is heuristic only: verdicts `Genuine / Suspicious / CrackSuspected / Unknown / NotInstalled`, always with evidence; read failures must yield `Unknown`, never `CrackSuspected`. Lab testing uses only `slmgr /skms 127.0.0.2`, never real crack tools.

## Workflow

The plan is executed task-by-task with TDD (failing test → implement → pass → commit). The user wants a summary plus next-step options after **each** task. Commits end with the `Co-Authored-By` line from the session's attribution reminder.
