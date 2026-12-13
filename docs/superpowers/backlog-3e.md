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

## Open
- Vendor scan software together with "Tải về…" (asked, the user first wanted the list of vendor software).
