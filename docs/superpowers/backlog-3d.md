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
