# Plan 3c — rulings, deferred findings

Carried from the SDD ledger (2026-12-12 to 2026-12-13). Plan: `plans/2026-12-12-secureinstaller-driver-3c.md`.

## Gate before any test build or release
- The user's approval of the rendered screens (`real-*.png` in `D:\SecureInstaller-3.1-anh-duyet\<dd-MM>`), including the new Vietnamese texts.
- The user is told before any test run starts (VMs, emulated USB) and says "test" (user, 2026-12-12).
- Checklist items 1–19 of `docs/e2e-server-checklist.md`. Items 13–15, 18 and 19 need a real USB printer and scanner. An emulated USB printer (Linux `g_printer` over USB/IP) is an untried idea, inside VMs only.

## User decisions
- 2026-12-12: mockups 1, 2, 4, 5, 6 approved; mockup 3 with the guide row on top and folded (v3); "Thiết bị đang kết nối", "Driver máy in, máy scan" with a type filter; every account sees the page; no typed error codes; USB only; `CAI-DRIVER.cmd` for other PCs, knowing that a file on a stick can be altered.
- 2026-12-13: the 16 real screens approved; a problem row must go by itself once the device works (`driver-problem-fixed`).

## Rulings made during execution
- **Event 808 is not used**: spooler wide, cannot be tied to a printer; it marked healthy printers as broken.
- **Driver reinstall is an allow-list** (events 215, 319, 365, 367 and a few codes). Paper, disk and cable errors end as advice and clear after a clean re-read.
- **A job printing for more than 30 minutes counts as stuck**; it is deleted only after a yes, so a real long print is safe unless the user agrees.
- **No downgrade**: a newer or unreadable installed driver of a working device stays.
- **"Đánh dấu đã xử lý" lists the exact reports covered** instead of comparing clocks. On a server only the admin's own marks count; in a folder vault anyone with the vault key could write one, as for every log entry.
- **A release found while the user types waits for "Đăng nhập"**; a PC left on the login screen does not update by itself.
- **Right-click .inf → Install is not used in the guide**: Microsoft documents it for `[DefaultInstall]`, which signed device drivers must not have.

## Deferred
- A reported device that is unplugged for good, or whose PC is never opened again, keeps its admin row until "Đánh dấu đã xử lý" or 90 days: only a read of the working device closes it.
- A waiting log entry of an account that never logs in on that PC again keeps "Lỗi sẽ được gửi…" showing for that action, even when one's own entry went.
- The report of a driver the device does not take (`DriverNotTaken`) has no wiring test; it shares the branch of `DriverInstallFailed`, which has one.
- The same fault on the same day after "Đánh dấu đã xử lý" is not reported again until the next day (once-a-day rule).
- From the package editor, "Máy in, máy scan" and "Cài phần mềm" open with the catalog from before the edit.
- A failed `AppendScanBook` is never resent: that line is missing until the next rescan of the machine.
- The one-time migration of `du-lieu-tong.csv` runs outside `IsBusy`, so closing can interrupt it.
- A WMI read that hangs is given up after 60 s, but its thread stays until Windows answers.
- Closing the app while the spooler is slow to stop can leave it stopped until the PC restarts or the next repair.
- Two same-model devices with different errors on one PC show as one admin row.
- The login still does its own full USB scan for `driver-seen`, beside the page's read.

## Not verified without hardware
- Every real repair action, the forced reinstall, "In thử", `CAI-DRIVER.cmd` with real pnputil and UAC, FAT32/exFAT sticks, Windows 10, a screen reader.
- Constants taken from memory or copies of `winspool.h` are listed in the Task 3 report; the reviewer agreed with them by reading only.
