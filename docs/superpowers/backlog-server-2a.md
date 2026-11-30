# Server Plan 2a — deferred review findings and rulings

Carried from the SDD ledger (2026-11-30) so plans 2b–2e can pick them up. Final whole-branch review: merge-ready after the fix wave 1673e58, with one residual below.

## Residual (load-bearing)
- Residual (load-bearing, surfaced to user): passwords CSV written after the account push — a failed write loses the random passwords; fix = write CSV before pushing accounts (FileMode.CreateNew)
- Residual minors: AfterForcedChange untested; HttpRequestException with a status code reads as "unreachable"; ResumableDownload 403 never yields MustChange; CSV holds plaintext — tell operators to delete it; plan doc/task-8 brief still mention --temp-password

## Rulings made during execution
- Ruling R1: Task 10 step 3 (mockups) and step 5 (real screenshots before a test build) stop for the user's approval — the user's standing rule in CLAUDE.md/memory overrides continuous execution — cost if wrong: one extra pause.
- Ruling R2: work on branch feat/server-2a in the main checkout (repo convention: feature branches, no worktrees) — cost if wrong: none, branch is isolated.
- Ruling R3: Task 1 bundle filtering lives in CatalogHeader.Open (signed header carries full bundles) — accepted; header reveals bundle item ids of hidden packages to low roles, low impact — cost if wrong: move bundles per-role later
- Ruling R4: commit trailers from subagents may name their own model (Sonnet 5.5) — accepted, attribution of who wrote it — cost: none
- Task 7: parked — no RED run recorded — Ruling: process gap, code is tested; cannot be redone after the fact — cost: none
- Ruling R6: Task 9 minors 1-3 (+6) are fixed now, not deferred — #1/#2 break Review Focus 1 (a cut download must resume, not restart/hang), #3 breaks the global constraint "all UI strings Vietnamese", #6 is a one-line pin — cost if wrong: one small extra round
- Ruling R7: Task 10 split — 10a = view models + AppServices server path + tests, NO XAML edits (dispatched now); 10b = XAML after the user approves the UI (memory rule: simple UI changes → ask the user whether pictures are needed) — cost if wrong: one extra dispatch
- Ruling R8: keep "Quét lại" in server mode (rescanning the own machine needs no other data and the user relies on it) — spec silent, plan list was about side-panel pages — cost if wrong: hide one button
- Ruling R9: migrated accounts get a RANDOM temporary password each (written to a CSV file the admin chooses, never on the command line), and the server enforces must_change (only /password, /logout, /heartbeat allowed until changed; empty new password refused) — closes the takeover without waiting for 2c — cost if wrong: admin hands out a list instead of one password
- Ruling R10: cheap minors folded into the same fix wave: hide the guest button in server mode until 2c, BEGIN IMMEDIATE in Sessions.Start, `throw;` in ResumableDownload, repeated 416 message, MaxConcurrentDownloads >= 1 guard — cost if wrong: small extra diff

## Deferred minor findings
- Task 3: minor (deferred): missing request fields → 500 instead of 400; empty new password accepted
- Task 3: minor (deferred): session tokens stored in plaintext (store SHA-256 instead)
- Task 3: minor (deferred): password change leaves other sessions open; wrong current password on /api/password not counted
- Task 3: minor (deferred): stale session rows accumulate; lockouts.machine_id case-sensitive vs session lock case-insensitive
- Task 3: note for user: per-(user,machine) lockout can be bypassed by forging MachineId (plan design) — consider per-user/IP throttling later
- Task 3: minor (deferred): in-flight correct password can slip in during the 10th parallel failure (unavoidable window)
- Task 4: minor (deferred): duplicate id|version or null Full/EntryHashes in push → 500 not 400; data path ending in separator → 500; ADS names (ab:c) pass IsSafeFileName
- Task 4: minor (deferred): snapshot comment says immutable but shares mutable Catalog lists; only Centre tested for admin 403 (add Unit/Guest); %2F test does not check status
- Task 4: minor (deferred): concurrent demotions of two admins can race past AdminCount; own password reset via upsert ends own session; IO failure during push returns 500 (old snapshot kept)
- Task 5: minor (deferred): 503/Retry-After slot path untested; key log row passes null unit (use s.Unit); data/file not slot-limited and no Range; MaxConcurrentDownloads not validated; "newest" data entry = last in list order
- Task 5: note: DataCopier.Copy now resolves all lines before copying (cleaner failure, portable behaviour change on errors only)
- Task 6: minor (deferred): null batch/element/Entry → 500 not 400; dedup key is global id (not username,id)
- Task 7: minor (deferred): infinite HttpClient timeout for JSON calls; bad URI aborts the probe; new(cert) copy undisposed; later mismatch reads as unreachable; unknown refusal code escapes raw; busy/403/400/callback paths untested
- Task 8: minor (deferred): Packager unlock may rewrite lockout counters in vault.meta; push-server command untested; push not transactional (retry works)
- Task 8: minor (deferred): e.Docs null not guarded; missing listed doc silently skipped (could fail loudly)
- Task 9: note: ZipInstallerTests.A_program_running_from_the_target_is_stopped… flaky in full-suite run (passes alone and on baseline) — check at final review
- Task 9: minor (deferred): MachineKey create race / corrupt file / ACL; log queue unbounded + lost on exit; docs buffered in memory; ServerClient thread-safety with concurrent SendLogsAsync not checked
- Task 9: minor (deferred): `throw ex` resets stack in ResumableDownload non-busy path; repeated 416 would surface as busy message
- Task 10a: minor (deferred): tests in ServerModeTests not in LoginViewModelTests/SessionSetupViewModelTests; no logout on forced-change cancel / catalog-open failure; admin notice page dead end (10b adds exit); ChangeOnServer lacks AccountLocked case; RetryCommand not tied to IsBusy; heartbeat/Shutdown paths untested
- Task 10a: note: ExeInstallerTests.A_child_left_running_does_not_hold_the_install_past_the_tail_wait flaky in parallel full run (passes alone) — second process-timing flake, check at final review
- Task 10a: minor (deferred): OpenServer catalog-open failure leaves server session logged in; other list closures not wrapped in Live (latent); open dialog at session loss not examined
- Task 11: minor (deferred): pin null output → generic error before friendly check; appsettings rewrite drops other keys; moved folder keeps old service path; publish -o not cleaned; Console.SetOut race in test; no test for unreadable old server.json
- Task 11: minor (deferred): stdin StreamReader not disposed; multi-line pin output edge case; PS $OutputEncoding path not run end-to-end
- Task 10b: minor (deferred): Logout/Shutdown duplicate server-logout line; notice-logout test doesn't assert LogoutAsync sent; role names inline literals; locked Border hard-codes TextBox metrics
- Task 10b: note: ChangePassword buttons now equal width (170) in folder mode too — consistent with the equal-width rule
