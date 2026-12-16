# Plan 3g — decision log

User decisions of 2026-12-16 (Vietnamese conversation):

- Uninstalling moves to a tab "Gỡ" beside "Bộ cài đặt"; "Tất cả phần mềm" keeps only Cài / Cập nhật ("—" for installed rows). Mockups 27a, 27b, 27c approved.
- The Gỡ tab lists every visible program of the PC (HKLM). Vault packages ("Trong kho") are removed by their package route, others by BCU (portable, runs only during a removal, never at Windows start).
- No "Nghi bẻ khóa" highlight and no protected list in the Gỡ tab (user: "bỏ phần mềm nghi mở khóa đi", "không cần bảo vệ").
- A short "Công dụng" under each package, "Phiên bản X · công dụng" (mockup 27d); the description table is in the plan, Task 6.
- Drivers signed only by their maker are accepted, not only WHQL; also meant for future software that needs it. Canon LBP 243dw and Ricoh SP 230DNw become normal drivers in Máy in, máy scan instead of script packages.
- Observed on the VM (1.0 test): uninstalling 7-Zip flashed a BCU window in the taskbar and said "Đang chạy script"; the confirm was a plain "Xác nhận" box. Plan 3g fixes all three.
