# Round 3e — charts, unit accounts, first release 1.0 (2026-12-13)

## User decisions
- The first version is 1.0 (nothing is installed anywhere yet); the window title shows it.
- Excel templates and `Script-mau` leave the workstation package (`SecureInstaller-BoQuanTri`). At the official release every package is split clearly (workstation / server / admin kit / Cập nhật); `SecureInstaller.Packager.exe` then belongs to the admin kit.
- Tổng quan keeps 8 charts: Máy theo đơn vị, Máy đã quét, Độ phủ quét, Lượt cài theo tuần, Cài nhiều nhất, Máy đang cần cập nhật, Máy nhận và trả theo tuần, Đơn vị sửa chữa nhiều nhất. "Máy sửa lâu nhất" is gone.
- A new unit gets its own account. The official vault starts with the portable version's unit list: export it there (Đơn vị › Xuất danh sách), import it into the new vault after setting the initial password.

## Rulings
- The list keeps unit names without marks and unique whatever the capitals, so two units never get the same account name.
- One machine = BIOS serial, else the PC name, as in the driver figures; cloned boards sharing a serial count as one.
- "Máy đang cần cập nhật" knows only what was installed through the program in the last 12 months.
- A unit account already logged in when its unit is deleted works until it logs out.
- Scan software (user, 2026-12-13): NAPS2 is the default; a vendor's own only for professional document scanners or when a unit needs the buttons on the device. A scanner driver added to a vault holding a package named "NAPS2…" starts linked to it; drivers already there are never changed.
- "Tải về…" has "Kèm phần mềm scan" (on): the linked app and its DuLieu files go to `phan-mem-scan` inside the driver's folder and `CAI-DRIVER.cmd` installs them after the driver. Only an MSI/EXE without scripts or post-actions, with arguments and a target cmd.exe takes as they are; otherwise the driver goes alone and the result says why.

## NAPS2 check (VM SI-CL1, 2026-12-13, NAPS2 8.6.1 MSI)
- The exported folder installed the Canon driver and NAPS2 with one run of CAI-DRIVER.cmd; the interface is Vietnamese (a few words stay English); OCR read a Vietnamese line with every accent right.
- `NoScannerSharing` hides only the button: Ctrl+G still opened the sharing window. `samples/naps2/appsettings.xml` drops that key and locks the shortcuts; Ctrl+G then does nothing.
- Not checked: a real scanner, and removing NAPS2 through the program.

## Open
- The editor's "+ Chọn file…" copies files only, not subfolders: NAPS2's `components` gets to the server through `push-server`.

## Kaspersky package and newer drivers for the vault (2026-12-13)

- `samples/Script-mau/7-cai-kaspersky.ps1` replaces the .cmd: reads what is installed, installs / upgrades in place / skips; KES older than 11.10 stops before anything is touched; the Endpoint Agent is left out beside KES 12.1 and newer (incompatible); a same-product-code MSI gets `REINSTALL=ALL REINSTALLMODE=vomus` (without it: error 1638). Never uninstalls anything. Not run with real Kaspersky installers: tests use fakes for the registry and msiexec.
- `ScriptRunner`: exit 3010/1641 = restart needed (was a failure); the last `LOI: …` line of a failed script is shown to the user.
- Newer drivers: `DriverReports.VaultRows` lists the vault's drivers with the version held (`DriverWantRow.Have`); the Cập nhật app keeps only a newer one ("Kho đã có bản mới nhất" otherwise). Checked live against the Microsoft Update Catalog (LiDE 110, P1505n). The screens wait for the user's approval (branch `wip/driver-moi`, pictures mau-11 to mau-13).
