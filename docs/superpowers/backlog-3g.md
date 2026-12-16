# Plan 3g — decision log

User decisions of 2026-12-16 (Vietnamese conversation):

- Uninstalling moves to a tab "Gỡ" beside "Bộ cài đặt"; "Tất cả phần mềm" keeps only Cài / Cập nhật ("—" for installed rows). Mockups 27a, 27b, 27c approved.
- The Gỡ tab lists every visible program of the PC (HKLM). Vault packages ("Trong kho") are removed by their package route, others by BCU (portable, runs only during a removal, never at Windows start).
- No "Nghi bẻ khóa" highlight and no protected list in the Gỡ tab (user: "bỏ phần mềm nghi mở khóa đi", "không cần bảo vệ").
- A short "Công dụng" under each package, "Phiên bản X · công dụng" (mockup 27d); the description table is in the plan, Task 6.
- Drivers signed only by their maker are accepted, not only WHQL; also meant for future software that needs it. Canon LBP 243dw and Ricoh SP 230DNw become normal drivers in Máy in, máy scan instead of script packages.
- Who removes what (user, 2026-12-16): removing programs outside the vault is allowed for every account except the admin. A folder-mode admin's Gỡ tab lists only "Trong kho" rows (`PackageListViewModel.CanOpenAdmin`); Cán bộ trung tâm, cán bộ đơn vị and khách see every program. A server admin has no Gỡ tab. The info band text stays.
- Observed on the VM (1.0 test): uninstalling 7-Zip flashed a BCU window in the taskbar and said "Đang chạy script"; the confirm was a plain "Xác nhận" box. Plan 3g fixes all three.

## Implementation notes

- BCU is started hidden: `Start-Process -WindowStyle Hidden` with its output redirected into files that go to the log. Its helpers (OculusHelper, StoreAppHelper, UninstallerAutomatizer) still flash a taskbar button for about 2 s; BCU-console has no switch for it, accepted by the user 2026-12-16 (a hidden desktop was the alternative).
- The registry list of the Gỡ tab is read on the UI thread (accepted: short).
- `PackageEntry.Description` is inherited by new versions.
- Maker-signed drivers are also accepted by "Nhập gói cập nhật" (shared `DriverCheck`, intended).
- Power loss in the middle of an install leaves the maker certificate in TrustedPublisher (accepted risk).
- `DriverInfChanged` now reads "so với bản đã ký" (the signer can be the maker).
- VM checks pending: BCU window stays hidden; Canon/Ricoh add + export run.
- `certutil -store TrustedPublisher <thumbprint>` exits 0 even when the certificate is absent ("-store command completed successfully"; checked on Windows 11 by the controller), so `CAI-DRIVER.cmd` asks PowerShell instead (`DriverExport.TrustedCheck`: `Test-Path 'Cert:\LocalMachine\TrustedPublisher\<thumbprint>'`, case-insensitive). certutil still adds (`-addstore`) and removes (`-delstore`, only when the script added it).
- A script package without uninstall_script no longer resolves to an empty script plan: it is removed by its Uninstall entry through BCU when it has one, else there is no plan ("Phần mềm này không hỗ trợ gỡ tự động", the marker stays). In the Gỡ tab such a marker-only row shows a disabled Gỡ with that text as tooltip (`RemoveRow.NoRoute`, from `UninstallService.CanUninstall`).
- Gỡ tab routing (final review): a "Trong kho" row goes the package route (`UninstallService.UninstallAsync`) only when the package has a route of its own — an explicit `Uninstall` spec, an `UninstallScript`, a zip package (its folder) — or when the row is known only by its install marker (zip/script packages without an Uninstall key get a row of their own). Every other row removes exactly the ticked Uninstall entry through BCU (`RemoveProgramAsync`, logged under its DisplayName — accepted), one queue item per ticked row, never merged (a script package without uninstall_script, side-by-side versions, x64 + x86 rows). Driver packages are not looked up for the tab.
- Accepted risk: a pre-3g client that has not self-updated yet cannot install a maker-signed driver, and an old admin exe saving the catalog drops `Description` / `VendorThumbprint`; self-update before login makes both unlikely.
- Accepted risk: a repair and a queued install of two drivers of the same maker at the same time can remove the certificate under the other run (rare). A failed removal in `TrustedPublisher.Dispose` is swallowed: the certificate may stay trusted, a done install never turns into a failure.
- Ricoh `cong-usb` (Ports class) is left out of the 1.0 vault; check on real hardware (checklist item 13).
- The Gỡ tab shows no "Công dụng": `RemoveRow.SubLine` is the publisher only (user, 2026-12-16). The empty-list texts and the `DriverInfChanged` wording were approved the same day.
- Nhật ký by feature (user, 2026-12-16, mockups mau-28a/28b approved): group buttons Tất cả · Phần mềm (install, uninstall, key, signer-change) · Quét máy (scan, rename) · Máy in, máy scan (driver-*) · Lỗi chương trình (app-error, error-fixed) · Khác (any other action), each with its count under the other filters; a "Chỉ dòng lỗi" switch keeps red results only (Cần khởi động lại / Bị chặn are not failures); the CSV button names the group. Built from the house `SegTab` bar and `ToggleSwitch` (the mockup's blue chip and checkbox), `LogRow.GroupOf` / `KindOf`.
