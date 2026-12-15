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

- `samples/Script-mau/7-cai-kaspersky.ps1` replaces the .cmd: reads what is installed, installs / upgrades in place / skips; a KES too old for the kit stops before anything is touched (Kaspersky's own lists: 14.2 takes 12.3+, 14.0/14.1 take 12.1+, 12.x take 11.10+; folder `kes-trung-gian` holds a step in between, installed first, then restart and run again); the Endpoint Agent is left out beside KES 12.1 and newer (incompatible); a same-product-code MSI gets `REINSTALL=ALL REINSTALLMODE=vomus` (without it: error 1638). Never uninstalls anything. Run on SI-CL1 (2026-12-13) with home-made MSIs carrying Kaspersky names and versions: the old script stopped at 1638 on agent 14.2 → 16.2, the new one passed clean, upgrade, repeat, refuse and two-step runs. Not run with real Kaspersky installers: the vendor page gives no direct link.
- 2026-12-15 (user): Kaspersky split into two packages in one bundle, Network Agent first then KES: `7a-cai-network-agent.ps1` and `7b-cai-kes.ps1` replace `7-cai-kaspersky.ps1`. Newest versions (KES 14.2, Network Agent of the KSC version, 17.0.0.3992 at most); no Endpoint Agent. A KES the kit cannot upgrade (12.1/12.2 under 14.2) is now uninstalled and the new one installed at once (user chose this over a step in between): the kit must read first, a failed removal keeps the old KES, a failed install after the removal says "MAY DANG KHONG CO KASPERSKY". Kits must come from the user's KSC (public Kaspersky links answer 404); not run with real installers yet.
- `ScriptRunner`: exit 3010/1641 = restart needed (was a failure); the last `LOI: …` line of a failed script is shown to the user.
- Newer drivers: `DriverReports.VaultRows` lists the vault's drivers with the version held (`DriverWantRow.Have`); the Cập nhật app keeps only a newer one ("Kho đã có bản mới nhất" otherwise). Checked live against the Microsoft Update Catalog (LiDE 110, P1505n). Pictures mau-11a, mau-11b, mau-13 wait for the user's approval.
- The user wants printers and scanners apart, and the scan app set without doing anything (2026-12-13). Tab Driver: two lists (a multifunction driver is in both); the Cập nhật app groups the same way. `DriverIds.LinkScanApps` runs on every catalog save: a scanner driver whose app the admin never picked (`DriverInfo.ScanAppPicked`) gets NAPS2, whichever came first. A linked scan app is fetchable by every account even while hidden.
- Vendor scan apps are not linked by themselves, checked 2026-12-13: winget has only Epson and Brother. `EPSON.EpsonScan2` is built for seven DS-530 family ids; `Brother.iPrintScan` 17.1 downloads .NET 10 while installing and fails with 12007 on a PC without Internet (VM run). Canon, HP, Ricoh, Kodak, Panasonic, Plustek, Avision: nothing in winget.

## Trials on the VMs, nothing coded yet (2026-12-13, evening)

- The user now wants the vendor's scan app before NAPS2 where the scanner is supported; how to link it waits for approval.
  - Brother iPrint&Scan 17.1.0.61 installs offline (57 s, exit 0) when `windowsdesktop-runtime-10.0.13-win-x86.exe` and `dotnet-hosting-10.0.13-win.exe` lie beside its setup; a runtime of another version installed first does not help. This replaces "fails without Internet" above.
  - Epson ScanSmart 3.7.20 (`/NODISP`) installs, but its setup never exits when run without a desktop session; not run through the program (`ExeInstaller.InstalledGrace` should end it). Epson Scan 2 `/NODISP` did not finish in 4 minutes without a scanner.
- Workstation MSI with `server.json` inside: WiX 5.0.2 (MS-RL; the maintenance fee starts with v6), 122 MB, files in `D:\SI-thu-msi`. Silent install 9 s on a clean VM, login to the server, uninstall leaves no folder. Not tried: the program updating itself over an MSI install, a newer MSI over an updated program, Group Policy.
- Resources (VM, 4 cores, program 3.3.2; % of the whole CPU): first seconds 16 % peak; login screen 0.3 %, about 80-120 MB; first scan 33 % peak, 200 MB; minimised after login 0.0 %, RAM going from 204 MB to about 100 MB in 4 minutes (private 224 MB). A window-less probe (`Installer.Core`, asks the server and reads USB devices every minute) under 0.1 % on average, 42-53 MB (private 12-17 MB).
- Re-packing the workstation MSI with another `server.json` (`D:\SI-thu-msi\Dong-goi.ps1`): the file sits alone in `server.cab`; makecab and the Windows Installer COM object replace it, 5 s, no WiX needed. Checked by extracting the result; the re-packed MSI itself was not installed on a VM.
- Clock: logins, sessions, lockouts and password changes use the server's clock, the connection checks only the certificate pin, so a wrong PC clock blocks nothing. Log entries, scans, repairs and pending rows carry the PC's clock: a wrong one puts them on the wrong day in Nhật ký, the charts, the 90-day lists and "newest scan". Proposed, not coded: the server corrects the time when a PC is off.
- Asked by the user, proposal sent, not coded: guest mode on start, "điểm danh" (which machines are used regularly), a window-less background part.

## Workstation MSI (approved by the user 2026-12-13, done)

`build/build-msi.ps1`, `build/may-tram.wxs`, `build/dong-goi-msi.ps1`; guide section 4.1. Run on SI-CL1 with MSIs made from the 3.3.0–3.3.2 releases: clean install; over a copy installed from USB; opened, self-updated 3.3.0 → 3.3.1 (MSI install); a re-packed 3.3.0 over the updated program (still there, updated itself again); upgrade 3.3.1 → 3.3.2; an older MSI over a newer one refused (1603); uninstall leaves nothing of the program. Not run: Group Policy, a double click by an ordinary user, installing while the program is open.

## User decisions, 2026-12-13 late evening

- MSI + re-pack file: approved (done, 83f7ff0). The program opens in guest mode: agreed; pictures mau-14a/14b wait for approval before coding.
- Attendance: the machine is rescanned at least every 7 days, with a chart in Tổng quan; pictures mau-15a/15b wait for approval.
- Not yet answered: the server correcting the time of log entries, vendor scan apps linked by themselves.
- Driver vault: grows only from devices the machines report; the user need not list models. (Superseded the same night: the user wants as many common models as possible downloaded first.)

## Night of 2026-12-13: approved and done

- Approved by the user: server time over two minutes off, guest first (mau-14a/14b), vendor scan apps linked by themselves, the background part with attendance and a rescan at least every 7 days (mau-15a/15b); in Tổng quan only "Máy hoạt động", in another chart style (mau-16, three styles, choice awaited). The background part is not coded yet.
- Network loss: before tonight a download gave up after about a minute without network, and the key and the data files did not wait at all. Now all of them wait until the network is back or Hủy (2dada23). The queue shows "Đang tải về x/y MB" (it stood at 0 %), and a kept part damaged by a power cut is downloaded again once (476362b).
- Run on SI-CL1 with the link slowed down (3.3.4, 3.3.5): cable out 2 min 36 s during TeamViewer (82 MB) → went on and installed; server service stopped 95 s → "Chờ mạng…" at 30 %, went on from 30 %; power cut at 59 % → reopened, ticked again, went on from 60 %, installed. Not run on the VM: loss during the key or DuLieu step (unit test only), loss during the install step itself.
- Clock, SI-CL1 47 minutes ahead: an install at 23:42 PC time is logged at 22:55, the server's time.
- Guest first on SI-CL1: opens as guest, wrong password stays guest, right one opens Tổng quan, Đăng xuất returns to guest. Pictures that-30…that-34 wait for approval.
