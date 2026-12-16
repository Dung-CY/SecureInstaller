# Plan 3g — decision log

User decisions of 2026-12-16 (Vietnamese conversation):

- Uninstalling moves to a tab "Gỡ" beside "Bộ cài đặt"; "Tất cả phần mềm" keeps only Cài / Cập nhật ("—" for installed rows). Mockups 27a, 27b, 27c approved.
- The Gỡ tab lists every visible program of the PC (HKLM). Vault packages ("Trong kho") are removed by their package route, others by BCU (portable, runs only during a removal, never at Windows start).
- No "Nghi bẻ khóa" highlight and no protected list in the Gỡ tab (user: "bỏ phần mềm nghi mở khóa đi", "không cần bảo vệ").
- A short "Công dụng" under each package, "Phiên bản X · công dụng" (mockup 27d); the description table is in the plan, Task 6.
- Drivers signed only by their maker are accepted, not only WHQL; also meant for future software that needs it. Canon LBP 243dw and Ricoh SP 230DNw become normal drivers in Máy in, máy scan instead of script packages.
- Observed on the VM (1.0 test): uninstalling 7-Zip flashed a BCU window in the taskbar and said "Đang chạy script"; the confirm was a plain "Xác nhận" box. Plan 3g fixes all three.

## Implementation notes

- BCU is started hidden: `Start-Process -WindowStyle Hidden` with its output redirected into files that go to the log (no taskbar flash).
- The registry list of the Gỡ tab is read on the UI thread (accepted: short).
- `PackageEntry.Description` is inherited by new versions.
- Maker-signed drivers are also accepted by "Nhập gói cập nhật" (shared `DriverCheck`, intended).
- Power loss in the middle of an install leaves the maker certificate in TrustedPublisher (accepted risk).
- `DriverInfChanged` now reads "so với bản đã ký" (the signer can be the maker).
- VM checks pending: BCU window stays hidden; certutil exit code for an absent certificate (`-store`); Canon/Ricoh add + export run.
