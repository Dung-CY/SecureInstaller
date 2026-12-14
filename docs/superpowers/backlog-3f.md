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
