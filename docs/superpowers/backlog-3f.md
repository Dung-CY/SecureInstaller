# Plan 3f — rulings, open checks

Plan: `plans/2026-12-14-secureinstaller-chay-ngam-3f.md`. Written inline on 2026-12-14. Tasks 1–6 coded; task 7 (VM) not run.

## User decisions
- Mockup 15b (Danh sách máy), chart style A (mau-16) in Tổng quan.
- 2026-12-14: no packaging yet. Real screens `may-01…04-*.png` in `D:\SecureInstaller-3.1-anh-duyet\14-12` wait for approval; a test build comes only after that.

## Rulings
- In server mode Danh sách máy also lists the machines of Dữ liệu tổng never scanned (`MachineSystemCompare.Result.Unscanned`), otherwise "Chưa từng điểm danh" would miss them. "Máy đã quét" and the ring of Tổng quan still count scanned machines only.
- The chart counts the same rows as Danh sách máy, so its figures equal the four tiles; its subtitle says "máy trong Danh sách máy" (the mockup said Dữ liệu tổng).
- One PC may hold several attendance rows (an identifier it could not read one morning); their days are joined (`Attendance.Lookup`).
- Folder mode keeps its tiles, "Thông tin máy" and "Ghi chú"; in server mode those two are tooltips and CSV columns.
- The background run reports devices without a driver, seen and fixed ones, not faults: a switched-off printer would flood the admin.
- A machine nobody ever signed in on is counted and scanned without a unit.
- `SharePanel` keeps 4 px for the smallest share.

## Known limits
- If a user opens the program at the very moment the silent update replaces the files, the window closes once and has to be opened again.

## Open checks (task 7, checklist item 21)
- The real scheduled task, `--background` as SYSTEM, the quiet update with its self-check in session 0, and the MSI custom actions: none has run yet.

## 15-12: approval by unit, sign-in box, lists for ~10,000 machines (mockups 17–21 approved by the user 15-12)
- "Đăng nhập" over the guest's screen keeps the login screen's look in a box (blue logo panel, form, "Tiếp tục ở chế độ khách" = Hủy).
- Duyệt máy opens on "Theo đơn vị": per unit the machines of Dữ liệu tổng, those that reported (server: switched on in the last 30 days; folder: scanned once), the rest, new machines and changes. Ticked units go up with one button; only rows whose unit is in the list. "(Chưa có đơn vị)" cannot be ticked, its link opens "Từng máy" on it.
- Nothing is ticked at first (one press must never approve thousands of machines). "Đặt đơn vị cho máy đã tích…" replaces typing the unit in each row; like the old in-row edit it is written only on approval.
- "Từng máy": one line per machine with "Dữ liệu tổng đang có" and "Nếu đưa lên thì"; the source is a filter and the pill's tooltip. STT is renumbered after every filter.
- Machine lists use `CompactRow` (36 px rows): 11–13 rows on a 1366 × 768 screen instead of 3.7–9. The machine dialogs open nearly as large as the main window. Dữ liệu tổng sorts by Đơn vị / Máy / Hãng (click, click again reverses).
- Danh sách máy shows the maker after the name on the same line (cut short on narrow screens, full in the tooltip and CSV).
- "Đổi đơn vị…" beside "Quét lại" (mockup 22, approved 15-12), every account including guests: the machine takes the new unit at once (cache, history line, login proposal), Dữ liệu tổng only when an admin approves "Chuyển đơn vị: A → B". A unit account can only move a machine to its own unit. The unit is picked from the list (typed only when there is no list); the computer can be renamed in the same box.
- A unit account signing in on a machine of another unit is asked (mockup 23): "Chuyển sang B" moves it as above; "Chỉ hỗ trợ, giữ A" keeps A for the session and for "Quét lại".
- Known limit: on a server a unit account receives only its own unit's DuLieu files (server rule), so while "only helping" another unit a package with per-unit files cannot copy that unit's file.
- A rename still asks the unit again after the restart (user, 15-12); until someone opens the program the background attendance reports that machine without a unit.
- Đơn vị tab uses the compact rows; Nhật ký (two-line help) and Lịch sử quét (pages of 200) keep theirs. "Chuyển sang sửa chữa" shows "Đã tích x / y máy".
