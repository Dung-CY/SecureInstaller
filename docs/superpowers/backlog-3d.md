# Plan 3d — rulings, deferred findings

Plan: `plans/2026-12-13-secureinstaller-loi-3d.md`. Written inline on 2026-12-13.

## User decisions (2026-12-13)
- The general log keeps the PC of each error; the tab "Lỗi" and the zip carry no machine information, not even the number of PCs. The Windows version stays.
- The name of the failing software may be in the file; the admin unticks internal software in the preview.
- Mockups 7, 8, 9 approved. Real screens: `real-17…19-*.png` in `D:\SecureInstaller-3.1-anh-duyet\13-12`.

## Rulings
- Masking is best effort (names the log knows + shapes), so the preview is part of the protection and says so.
- A device that works again closes its row in "Thiết bị cần xử lý", not in "Lỗi": the cause is still worth studying.
- The default of "Đánh dấu đã sửa" is the server's release when a program or update error is ticked, else "Đã sửa gói".

## Deferred
- A fault of a PC nobody logs in to again stays on that PC.
- An error while a log entry is written is kept in the crash log only (no loop).

## VM run (2026-12-13)
Items 1–12, 16, 17, 20 of `docs/e2e-server-checklist.md` passed; 13–15, 18, 19 need real USB hardware. The gate of `backlog-server-2d.md` (elevated update on a VM) is passed, power cut included.

Found and fixed during the run:
- `install-server.ps1` took "name ip" as one address.
- Tab contents were not exposed to screen readers (UI Automation).
- After the forced password change the login waited for "Quay lại"; it goes on by itself.
- Times and process ids of an MSI log were masked as addresses.
- A scan made while the server was unreachable reached the log but never the machine list: its scan-book line now travels in the log queue (`ScanBookEntry.LogAction`) and the server puts it into the book. Needs the new server program.
- Packager kept the admin account busy for 3 minutes after push-server / push-data.

Seen there, all seven fixed on 2026-12-13 after the user agreed (`AskBox` replaces the Windows Yes/No box): the status line pushes the admin page down; the finished queue still says "Có thể thu nhỏ…"; "Kho phiên bản" of the side panel is not refreshed after admin edits; Yes/No buttons are English; "key" is shown raw in Nhật ký; the password box is cleared when only the connection failed; the uninstall detail ends with BCU console text.
