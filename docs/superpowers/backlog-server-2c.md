# Server Plan 2c — rulings and deferred review findings

Carried from the SDD ledger (2026-11-30 to 2026-12-02). The final whole-plan review (6950d07..de624b8) found three Important items: server guest login, signing key after a lost reply, log page size. All three are fixed in the final fix wave.

## Needs the user
- `Strings.ServerAdminLater` ("Quản trị qua máy chủ sẽ có ở bản cập nhật sau.") is now wrong for an Admin account without a key: Quản trị over the server exists, and that account's login could not unwrap the signing key. The new wording needs the user's approval.
- New string from the fix wave, to be confirmed by the user: `Strings.SigningKeyUnsure` (own password change failed, the old password is back, the stored key may follow the new one).
- Operator docs: there is no admin password recovery on the server. The signing key opens only with the admin's password.

## Rulings made during execution
- Ruling R1: Task 6 Step 3 waits for the user's approval of mockups 190/191; real-screen PNGs before any build — user's standing rule — cost: one pause.
- Ruling R2: same branch feat/server-2a — cost: none.
- Ruling R3: subagent commit trailers may name their own model — cost: none.
- Ruling R4: cheap Task 1 minors fixed in the same round (Centre unit stored unvalidated; Release/SetGuest not in one transaction; DeleteBlob IOException → 409) — trust boundary and data integrity — cost: small.
- Ruling R5: Task 2 minors 2, 3, 5, 6, 7 fixed in the same round — cost: small.
- Ruling R6: SaveUser, CreateUnitAccounts and DuLieuDir added to IAdminBackend in Task 3 rather than amending the Task 4/6 file lists — cost: small.
- Ruling R7: Task 4 minors 1, 2, 4 fixed in the same round — cost: small.
- Ruling R8: Task 5 minors 1-4 fixed in the same round — cost: small.
- Ruling R9: Task 6 minors fixed in the same round (server admin NameCheck/ProposeFromLogin, RefreshUsers overlap, zeroed key, DuLieu re-save check) — cost: small.
- Ruling R10: server guest login wired now (existing folder button, no new design; render 197) — the Guest role and the Khách column are useless without it — cost if wrong: one revert.
- Ruling R11: the fix wave also clears staged files on editor cancel and writes this file — cost: none.
- User 2026-12-01: 190/191, 192 (the server keeps the two visibility columns) and 193 approved; portable stays unchanged.

## Deferred minor findings and notes
- Task 1: bulk accounts share salt+hash until each changes its password (harmless while shared)
- Task 1: no test for DeleteBlob InUse → 409; Sessions.End compares username case-sensitively (uses the stored row name, ok)
- Task 2: PasswordsFileExists gives no hint to discard the old CSV on re-run; PushAccountAsync unbounded; NotAdminException/progress strings inline in VaultPush
- Task 4: orphan docs of removed versions stay on the server (disk only)
- Task 4: docs layout changed (docs/<blobFile>/) with no migration — no server deployed yet, re-push suffices; probe race if step 1 still running server-side after the 30 s timeout; /api/password has no lockout on a wrong current password
- Task 5: NameCheck (setup screen) still sync; ImportMachineList reads its local file on the UI thread (local only)
- Task 5: repair save still reads IntakeCard fields after await (cards editable while busy; consistent, not corrupting)
- Task 6: Back rebuilds Tổng quan each time; Thêm đơn vị in Duyệt máy is folder-only for a server admin; OpenServer key wiring untested end-to-end; check whether the scratch VaultSession key reaches the disk
- Task 6: HasBundle reads a stale cache after a lost-reply push
- Task 7: AddPackage of an existing id inherits neither Hidden nor flags (pre-existing)
- Final review: the editor's DuLieu preview is empty in server mode, and there is no way to delete a DuLieu file on the server
- Final review: Dispose zeroes the shared signing key while a publish may still be running (it then fails safely)
- Final review: EnterInstall runs ReadMaster/ProposeFromLogin on the UI thread for a server admin
- Final review: Nhật ký — use the server's from/to/action filters and paging instead of a full pull (pages are now 200 entries, each bounded to 30 s)
- Fix wave: a key upload that timed out could in theory still be applied by the server after the old password's key was stored again; closing it needs an ordered (versioned) key upload

## From the re-review of the final fix wave (2026-12-02)
- Own password change whose revert outcome is unknown (no answer at all) shows SigningKeyMismatch, whose advice may be the wrong way round; needs its own wording.
- Notice page of an admin whose key does not open: offer "Đổi mật khẩu" there, it would make every mismatch recoverable in the app.
- Quản trị reopened during a publish that then fails: its staged DuLieu files go up with the next change of the open screen.
- Side-panel navigation stays enabled while the editor or Quản trị is saving: two AdminViewModels can use the backend at once.
