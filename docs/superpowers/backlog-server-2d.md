# Server Plan 2d — rulings, deferred findings and notes for the server guide

Carried from the SDD ledger (2026-12-02 to 2026-12-07). The final whole-plan review (9cd2ebb..4b86735) found no Critical issue; its two one-line fixes (folder mode does not load the Máy chủ tab; the startup sweep also catches UnauthorizedAccessException) are in ba2a016.

## Gate before any test build or release
- The update path has never run for real. On a VM: fresh USB install, an update (download, self-check, file-by-file apply, restart), a kill during the apply and a restart, plus one refused and one 90 MB upload against the Windows Server VM. Steps: docs/e2e-server-checklist.md.

## Rulings made during execution
- Ruling R1: order 1,2,4,3,5,6 — Task 3 consumes ClientState of Task 4 — cost: none
- Ruling R2: Task 1 never downgrades an installed copy, never replaces server.json — an old USB copy must not undo updates — cost: one branch
- Ruling R3: Task 3 replaces files one by one with a pending marker instead of renaming the folder; the staged signed exe applies — a power cut between renames leaves no program, and the zip has no tools\BCU — cost if wrong: one class
- Ruling R4: ClientState floors keyed by the signing public key — a rebuilt server would lock every client out — cost: one field
- Ruling R5: UI parts of Tasks 3 and 5 wait for the user's mockup approval; the rest goes on
- Ruling R6: installed server.json is replaced when missing, unusable or of another signing key; same key keeps the installed one — otherwise a wrong first file or a rebuilt server can never be repaired by copying the folder again — cost if wrong: one condition
- Ruling R7: -Version stamping (default 3.3.0) moves from Task 3 to Task 1 — every build is 1.0.0 today, so a newer build would be ignored — cost: none
- Ruling R8: the signed release manifest travels in headers X-Release-Json / X-Release-Sig, not in the query — out of URL logs — cost: Task 5 uses the headers
- Ruling R9: the server refuses a list whose pin is not its own certificate; certificate renewal (several pins) goes to the backlog — cost: moving to a server with another certificate needs a hand-copied server.json
- Ruling R10: separate slot pool for app zips, no per-IP cap — a slow reader can still stall updates, never installs — cost: small
- Ruling R11: a hand-copied server.json of the SAME key is not taken over an installed one (an old USB folder must not undo a newer list or pin); after a certificate change the admin overwrites C:\Program Files\SecureInstaller\server.json directly — goes into the server guide — cost: one manual copy per machine
- Ruling R12: an older catalog gets its own text (Strings.CatalogRolledBack with both version numbers) instead of VaultTampered — an honest restore must not read like an attack — user may reword — cost: one string
- Ruling R13: the staged exe must pass --self-check (App resources + MainWindow, no session) before anything is replaced — a release that cannot open would lock every client out — cost: one startup mode
- Ruling R14: no "Dùng bản hiện tại" during the download: the user decided that a newer client installs before anything else; shorter timeouts instead; asked the user
- Ruling R15: an offline entry is sent only by a session of its own account (others stay queued; the 5000 cap bounds them) — the server stamps the session user, so the audit would lie otherwise — cost: logs of an account that never logs in again wait until the cap drops them

## User decisions
- User 2026-12-02: approved mockups 231 (startup card; buttons Thử lại / Dùng bản hiện tại) and 232 (Quản trị › Máy chủ). Real-screen PNGs still needed before any build
- User 2026-12-03: InstallingNote reworded (committed after a1a4a3c). Approval of 241-243, the checking card, the new strings still open
- User 2026-12-03: approved shots 242, 243. Still open: 241 re-render (new note), 244 checking card, the three install/update strings, CatalogRolledBack text, button during download (R14)
- User 2026-12-03: approved the checking card (idea; shot 244 still to be shown), InstallFailed / UpdateWrongVersion / UpdateNotApplied, CatalogRolledBack. Open: button during download (R14 stands: none)
- User 2026-12-03: approved shots 241 and 244 (241-244 all approved). UpdatingNow text not commented, kept
- User 2026-12-07: approved shots 251/252. Reported portable bug: after adding a package and hiding it, every login (admin too) shows VaultTampered

## Deferred minor findings
- Task 1: minor (deferred): a program DLL lost later is not repaired by a same-version source; -Version must be raised for every release (put it in the release guide) [both written in docs/HUONG-DAN-MAY-CHU.md §6, §9.2]
- Task 1: minor (deferred): an installed folder missing a DLL at the same version is not repaired (carry to Task 3 if cheap); BOM in ClientInstallTests.cs
- Task 2: minor (deferred): hash-and-save loop close to ServerVault.SaveAsync; old release zips never pruned
- Task 2: minor (deferred): startup sweep does not catch UnauthorizedAccessException; release list verified on every open call; ServerVault.Validate NRE on null EntryHashes (admin only)
- Task 4: minor (deferred): WriteAtomic rename not write-through; push-server never logs out (admin account busy ≤3 min on the same PC, other machine id)
- Task 3: minor (deferred): staging folder chain not trusted → release downloaded at every start
- Task 3: minor (deferred): no upper bound on resumes of a half-done replace; "withdrawn" inferred from a second request
- Task 5: minor (deferred): DLL-less zips refused though clients accept them (ask the user with the data refusal); no cancel on session end; mid-body refusal reads as unreachable; tab load outside IsBusy; NoVault 409 → "changed elsewhere"; no retry button on a failed tab load
- Task 6: minor (deferred): ServerClient.User set after Login returns (tiny window if a client were reused across logins)
- Task 6: minor (deferred): WriteLog rewrites the whole state file per entry (off the UI thread); scan/rename logs now async (tiny window at exit); the cap test's log assertion is nearly vacuous
- Final review: no domain separation in signatures (AppRelease, ServerList, catalog header and master blob are told apart by JSON shape only; a type prefix is cheapest before the first release).
- Final review: a refused --apply-update reopens nothing; a damaged half-done update (antivirus) is never healed automatically; a failed client self-check shows the "another window" text; files a newer release no longer ships are never removed.
- Ask the user: zips without the five *_cor3.dll files are refused although clients could fill them in (proposed: keep refusing).

## For the server guide
- [written in docs/HUONG-DAN-MAY-CHU.md] restoring an older server backup → clients refuse (VaultTampered); recovery steps needed
- [written in docs/HUONG-DAN-MAY-CHU.md] recovery after restoring an older server backup: on the admin PC delete %ProgramData%\SecureInstaller\client-state.dat, log in, publish (e.g. save Cấu hình) until the version passes the number the clients show. Backlog: let the admin publish past the floor in one step, with a confirmation
- [written in docs/HUONG-DAN-MAY-CHU.md] the same lockout when an empty server is filled again from the folder vault with a lower version
- [written in docs/HUONG-DAN-MAY-CHU.md] never put the server DataDir under %ProgramData%\SecureInstaller
- [written in docs/HUONG-DAN-MAY-CHU.md] test the exact release zip on a VM before publishing; withdrawing a broken release does not help clients that took it, only a higher version does
- [written in docs/HUONG-DAN-MAY-CHU.md] a machine stuck in a half-done update: restart, else delete %ProgramData%\SecureInstaller\update and copy the program folder again; a failed self-check's reason is in crash.log
- [written in docs/HUONG-DAN-MAY-CHU.md] Release versions only go up: build with -Version x.y.z raised every time (default 3.3.0); a published release cannot be withdrawn, only replaced by a higher one; a too-high version by mistake is permanent (recovery: delete %ProgramData%\SecureInstaller\client-state.dat on every machine).
- [written in docs/HUONG-DAN-MAY-CHU.md] The release zip: the published SecureInstaller folder (top folder SecureInstaller\ or the root), with the exe and the five *_cor3.dll; tools\BCU not needed; refused with vault, logs, sessions, DuLieu, *.csv, *.enc or vault.meta (anyone on the LAN can download it); the admin PC runs its --self-check (up to 60 s) before uploading.
- [written in docs/HUONG-DAN-MAY-CHU.md] Clients update only when the program is opened, before login; the download cannot be skipped; an open SecureInstaller window in any session postpones it; failures show "Thử lại" / "Dùng bản hiện tại".
- [written in docs/HUONG-DAN-MAY-CHU.md] Reasons are logged in %LOCALAPPDATA%\SecureInstaller\crash.log of the account that ran the program (with UAC: the admin profile).
- [written in docs/HUONG-DAN-MAY-CHU.md] A stuck half-done update: restart; else delete %ProgramData%\SecureInstaller\update and run a USB folder of a NEWER version, or copy the files by hand into C:\Program Files\SecureInstaller (a same-version folder copies nothing).
- [written in docs/HUONG-DAN-MAY-CHU.md] First install: run SecureInstaller.exe from a USB folder with server.json, as admin; it installs to C:\Program Files\SecureInstaller, makes all-users shortcuts and restarts from there; an older folder never downgrades.
- [written in docs/HUONG-DAN-MAY-CHU.md] Address list: clients take a new list after their next login and use it from the next start; keep the old address alive during a move; the list carries the current certificate pin; a new key pair = new pin = hand-copied server.json.
- [written in docs/HUONG-DAN-MAY-CHU.md] Floors are per signing key: a server rebuilt with a new key starts from empty floors and needs a hand-copied server.json.
- [written in docs/HUONG-DAN-MAY-CHU.md] Offline logs: in client-state.dat (DPAPI), at most 5000 per server, sent at the next login of the same account (guest entries by the next guest), only the newest 10 queued scans keep their report body; deleting the file drops the floors and the unsent logs.
- [written in docs/HUONG-DAN-MAY-CHU.md] Server: three open routes (/api/app/latest, /api/app/package/{v}, /api/server-config); app zips have their own download pool; MaxAppZipBytes 1 GiB; old zips are never pruned; uploads fail after 60 s without progress.
- [written in docs/HUONG-DAN-MAY-CHU.md] A local user can delay updates (holding the mutex name, running the installed exe unelevated); the program still opens and the skip is logged.
