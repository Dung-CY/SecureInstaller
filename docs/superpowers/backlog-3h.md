# Plan 3h — decision log (Thông báo)

User decisions of 2026-12-16 (Vietnamese conversation):

- Approach A: a small notifier exe (`SecureInstaller.ThongBao.exe`, .NET Framework 4.6.2, asInvoker, ~0.7 MB), no tray icon and nothing running all the time. It is started by the scheduled task `SecureInstaller - Thong bao` (Users group, least privilege, at logon + 1 min and every 4 h) and only reads `%ProgramData%\SecureInstaller\thong-bao.json`, written by the SYSTEM background run. .NET Framework because a self-contained .NET 8 exe (~60 MB) would break the 120 MB budget.
- Mockups 25a/25b (corner box), 25c (banner), 29a (admin page), 29b (page of every other account), 29c/29d (Quản trị in four groups) approved; real renders that-30a/30b and that-31a..e approved.
- "Thông báo" is a side-panel item for every account in server mode, right after "Cài phần mềm" (user, 2026-12-16). Folder mode has no item, no banner, no task.
- Quản trị tabs in four groups: Kho phần mềm (Phần mềm, Bộ cài đặt, Driver), Người dùng (Người dùng, Đơn vị), Theo dõi (Nhật ký, Lịch sử quét, Thiết bị cần xử lý, Lỗi), Cài đặt (Cấu hình quét, Máy chủ); a group shows the sum of its tabs' red counts as a pill.

## Implementation rulings

- A: the notifier keeps its own copies of the file names (`thong-bao.json`, `thong-bao-da-doc`, `.doc`, `.hien`); a test reads a file written by `NoticeFile.Write` so they cannot drift.
- B: a notice box starts `SecureInstaller.exe --thong-bao` (opens on the Thông báo page after login, ignored in folder mode); the updates box starts it without arguments.
- C: the open `GET /api/notices` gives `SentBy = ""`; only the admin route names the sender.
- D/E: read/shown marks older than 60 days are pruned by the background run, but only marks of notices not active in the same run's fetch, and never when the fetch failed.
- Marks folder trust: the SYSTEM run reads and prunes `thong-bao-da-doc` only when it is a real folder (no junction) owned by Administrators, SYSTEM or the running account; a junction is removed (link only), an untrusted folder is moved aside to `thong-bao-da-doc.cu-<guid>` and a fresh one created — never re-secured in place (a swap to a junction would redirect the ACL change).
- "Đã đọc" counts machines (`MachineSystemCompare.Canon(ids)`), never Windows users. Dates come from the server.
- The admin page uses its own `AdminViewModel` built with `noticesOnly` (units + sent list only, no log read, no `DiscardDuLieu`); a failed first load is retried when the page is opened again.
- The short-window scroll of the admin page was dropped (the main window opens maximised).
- `SegTab` now hosts a `ContentPresenter` (a group label carries a count pill).

## VM run (16/12/2026)

- Checklist item 22 passed (results in `docs/e2e-server-checklist.md`). Bug found and fixed: the side item "Thông báo" was always hidden — `NullToCollapsed` only handles strings; now `MainViewModel.HasNotices` (`2973053`).

## Open

- The corner box on a real Windows logon (the run started the task by hand) and deleting a mark from a standard Windows account (only read with `icacls`).
- Done (663c4fa): the "Gửi tới" unit pop-up has a search box (same matching as the unit filter, marks ignored; ticks kept while hidden; cleared on close).
- `%ProgramData%\SecureInstaller` itself is not protected by the program; a standard user who creates it before the first install could plant a junction at the parent level. Checked in the final review.
