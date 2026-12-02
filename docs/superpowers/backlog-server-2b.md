# Server Plan 2b — rulings and deferred review findings

Carried from the SDD ledger (2026-11-30). Final whole-plan review: ready to merge; fix wave bd4f0c4.

## MUST land with plan 2c (before server admins get the signing key) — closed 2026-12-02
- **DONE (2c Task 5; Quản trị in Task 6; the setup screen's NameCheck stays in backlog-server-2c.md).** Save/delete/refresh commands of the machine and repair screens still block the UI thread in server mode (up to ~30 s per click when the server is down); admin approve/import chains 4–6 calls. Make them async (Task.Run) like LoadAsync.
- **DROPPED by the one-admin amendment (2026-11-30): one admin account and its session lock rule out two admins saving at once.** Dữ liệu tổng lost update: two admins saving at the same time — last writer wins and an approved machine can vanish from both lists. Add an optimistic check (PUT carries the savedAt/hash it was based on; server returns 409 when current differs).
- **DONE (2c Task 5: safe write orders and their tests).** EditPending (RemovePending then AddPending) and master save then AppendRemoved are two calls each — order or combine them so a failure cannot lose data.

## Rulings made during execution
- Ruling R1: Task 6 XAML (if any) and the final .png stop for the user's approval — user's standing rule — cost: one pause.
- Ruling R2: same branch feat/server-2a (repo convention) — cost: none.
- Ruling R3: subagent commit trailers may name their own model — cost: none
- Ruling R4: folder-mode guests keep ClientSession.Data (plan said null) — portable behaviour must not change (guest scans still reach the scan book, login proposal still queued); screens stay closed to guests — cost if wrong: one line
- Ruling R5: AdminViewModel keeps MasterDb.For for the Đơn vị machine counts until 2c (admin screens are folder-mode only in 2b) — cost: one more call site to move in 2c
- Ruling R6: Unit may POST pending (role table: any non-guest adds to Chờ duyệt) — the table wins over the test name in the plan — cost if wrong: unit accounts can queue machines for approval
- Ruling R7: Task 3 minors 1-4 fixed now (batch cap, null elements → 400, guest scan-book entry size/required fields, invariant date parsing) — validation at a trust boundary (guest login needs no secret) — cost: one small round
- Ruling R8: plan defect — two types named MasterBlob (Core.Server DTO record, Core.Scanning static class) clash; rename the static class to MasterSigner (Sign/Open), DTO stays MasterBlob; Task 5 uses MasterSigner.Open — cost: rename now vs aliases spreading to the client
- Ruling R9: final fix wave = NameCheck gate + raise the 5 s bound of Sync_over_async_does_not_deadlock_on_a_UI_thread; the two Important items go to plan 2c (must land before server admins get the signing key) — cost: none in 2b (unreachable)

## Deferred minor findings and notes
- Task 2: minor (deferred): path overload of ProposeFromLogin now test-only (production IMachineData overload untested directly); session.Data! behind admin check (Task 6 must keep admin vault ⇒ Data); test duplicates UnitUpdater lambda; RepairStore.Export grep leftover (export only)
- Task 2: note for user: smoke-test portable mode (admin, user, guest: badge, Tổng quan, Sổ sửa chữa) before release
- Task 3: note for user: a Unit account can queue/replace a compatible waiting machine with any Source (role table allows adds by any non-guest)
- Task 3: minor (deferred): scan-book size cap counts UTF-16 chars; null elements inside Macs/Disks not rejected; 501-item test only on pending routes
- Task 4: minor (deferred): backup-info checks twice; 32M cap unreachable behind Kestrel's 30 MB default; null machine entries not rejected in MasterSigner.Open; no 403 test for Unit/Guest on master reads
- Task 5: minor (deferred): chunked writes not atomic (retried AppendRemoved duplicates earlier chunks); 30 s bound per call not per member; timeout mapping / chunk-boundary duplicate / AppendRemoved+ReadRemoved / backup-info 404 untested
- Task 6: minor (deferred): folder-mode LoadAsync on scan-book failure now keeps rows and IsLoaded false (behaviour change, arguably better); stale success Status beside a failed refresh; Unit NameCheck makes a 403 request (harmless)
- Task 6: minor (deferred): LogScan worker may call WriteLog concurrently with the UI thread; a count task alive across logout can write _pendingCount into the next session; repair screen has no busy indicator; NameCheck and save/approve/import commands still block up to 30 s when the server is down
