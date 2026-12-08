# Server Plan 2e — rulings, deferred findings

Carried from the SDD ledger (2026-12-07 to 2026-12-08). Plan: `plans/2026-12-07-secureinstaller-server-2e-import-guide.md`. Range 47cd3c3..2b0d0b6. The final whole-plan review found no Critical issue; its Important finding (a late `--continue` overwrote live server data) and Minor M1 are fixed in 2b0d0b6.

## Gate before any test build or release
- Unchanged: the VM pass of `backlog-server-2d.md`, now as tickable steps in `docs/e2e-server-checklist.md` (items 11 and 12 added: server program update keeps the certificate; certificate change after a saved address list).

## Rulings made during execution
- Ruling R1: `Strings.ImportNeedsVault` (server without this vault) kept — it stops a half import that would fail at the master with 409 — cost: one string for the user to approve
- Ruling R2: a client refuses a server list whose certificate pin differs from its installed server.json (`ServerConfig.TryReplace`) — the server only stores a list with its current pin, so another pin can only be a list saved before a certificate change; taking it locked every client out after `-NewCert` — cost: a list can never change the pin (it never could in practice)
- Ruling R3: `push-data --continue` is refused (`Strings.ImportTooLate`, new, for approval) unless the server's current Dữ liệu tổng has the save time of the folder's current or backup list — an approval on the server always changes it — cost: repairs edited on the server before any approval are still overwritten (the guide warns: `--continue` only right after an interrupted import)

## Deferred (minor)
- Log ids depend on the Packager version: finish `--continue` with the same Packager (in the guide).
- Removed-row dates take the importing PC's time zone (in the guide).
- The report counts rows sent, not rows newly stored; unreadable log files/lines are skipped silently; cancellation only between batches.
- The admin import log route stays open after the import: the Admin account can write log entries under any user name (admin-only by design; could be limited to an empty server or logged under the real admin).
- `--continue` written before the root path takes the root as its value (usage error; the guide puts it last).
- Log batches of up to 8 MB with a 30 s call timeout: a slow WAN link cannot finish (guide: run on the LAN).
- No session heartbeat during a long import (push-server too): an Admin login elsewhere after 3 minutes takes the lock and the import must be rerun.
- `install-server.ps1` does not refuse a DataDir under `%ProgramData%\SecureInstaller` (guide only); Event Viewer as the server's log is unverified until the VM pass.

## User decisions
- User 2026-12-08: approved the texts of `Strings.ImportNeedsVault` and `Strings.ImportTooLate`, and keeping the refusal of release zips without the five `*_cor3.dll` files.
