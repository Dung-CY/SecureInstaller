# Plan 3f — Background part and attendance ("điểm danh")

**Goal:** every workstation reports to the server without anybody opening the program: which days it was on, its machine data at least every 7 days, its printer/scanner faults, and it takes new releases by itself.

**Approved by the user (2026-12-13 night):** pictures mau-15a (idea), mau-15b (Danh sách máy). In Tổng quan only the chart "Máy hoạt động", style from mau-16 (A / B / C, the user picks).

**Architecture:** a Windows scheduled task (SYSTEM, 3 minutes after start-up, then every 4 hours, also after a missed run) starts `SecureInstaller.exe --background`, which does its jobs once and exits. No process stays in memory, so the program file is not held open: the self-update refuses to run while another SecureInstaller runs from the install folder (`UpdateHost.OtherInstance`).

## Rules
- It never installs, removes or repairs other software and never shows a window.
- No login: the server takes the report at one address open to every machine, `POST /api/presence`. It only adds; nothing can be read there.
- Folder mode (no `server.json`): no task, no attendance.
- The day is the server's day, not the PC's.
- Groups over 30 days: Thường xuyên ≥ 15 days, Không thường xuyên 1–14, Không hoạt động 0, Chưa từng điểm danh = never reported.
- A machine is matched to Dữ liệu tổng with `MachineSystemCompare.Compatible`, as everywhere else.

## Tasks
1. **Server: store and read attendance.** Table `presence(machine_id, day, host, unit, ids, PRIMARY KEY(machine_id, day))`, rows older than 400 days dropped. `POST /api/presence` (no session): at most 64 KB, host and ids required, one row per machine and day, at most 20,000 new rows a day; log entries only of the actions `scan`, `scanbook`, `driver-missing`, `driver-seen`, `driver-problem`, `driver-problem-fixed`, written as user "Tự động". `GET /api/machines/presence` (Admin, Centre): per machine days in the last 30, last day, ids. Tests: twice a day counts once; another action refused; a unit account gets 403.
2. **Client: `--background`.** New `BackgroundRun` (Core): attendance first, then a rescan when the cached scan is 7 days old or older, then the printer/scanner reports, then the update. One failing job does not stop the next; everything goes to the crash log, nothing to the screen. A machine whose unit was never entered reports without a unit. Tests with fakes, no real task.
3. **Update from the background.** Stage as today; apply only when no window of the program is open, and start nothing afterwards (a window started by SYSTEM would be invisible). Tests: open window → left for the next run; a refused release is not downloaded again.
4. **The scheduled task.** Registered by the first-run install and by every start of the installed program when missing or pointing elsewhere; by the MSI through a deferred custom action `SecureInstaller.exe --register-background`, removed on uninstall.
5. **Danh sách máy** as in mau-15b: four tiles (click = filter), columns Hoạt động, Trong 30 ngày, Bật lần cuối, Quét lần cuối, filter "Mọi mức hoạt động", the same columns in the CSV.
6. **Tổng quan:** the chart in the chosen style.
7. **VM:** restart without logging in → the machine shows "Hôm nay"; server off at that moment → reported at the next run; scan date set 8 days back → rescanned; a new release taken without opening the program; MSI install and uninstall leave no task behind.

## Review focus
- Cloned boards (same BIOS serial): two machines must not share one attendance row.
- A wrong PC clock must not move the day or the 7-day limit.
- 1,000 machines starting at 7:30 at once: the start-up delay is spread at random over 10 minutes.
- The user opens the program while the background run is busy: both must work, the scan cache must not be damaged.
- Guest mode switched off: attendance still works.
