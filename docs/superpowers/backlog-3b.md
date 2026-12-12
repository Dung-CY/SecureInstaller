# Plan 3b — rulings, deferred findings

Carried from the SDD ledger (2026-12-10 to 2026-12-12). Plan: `plans/2026-12-10-secureinstaller-driver-3b.md`. Spec: `specs/2026-12-09-secureinstaller-driver-design.md`.

## Gate before any test build or release
- Unchanged: the VM pass of `backlog-server-2d.md` (`docs/e2e-server-checklist.md`).
- New items 13–15 of that checklist, not yet run. They need a real USB printer and scanner: pnputil, the code-28 wait, the default printer and the hardware IDs have only been tested with fakes.
- The user's approval of the rendered screens in `D:\SecureInstaller-3.1-anh-duyet\10-12` (`real-*.png`).

## Rulings made during execution
- **The queue carries only a package**, so `DriverInstaller` scans again to find the device. A device unplugged in the queue fails with a message.
- **pnputil exit 259 is accepted** (staged, no device updated): companion INFs commonly return it. The code-28 poll decides success. An unreadable device (code -1) counts as failed, so no default printer is set on an unverified device.
- **Only top-level INFs are checked and installed.** INFs in subfolders are packed but ignored.
- **Every usable catalog hit is tried until one passes**, at most 6 downloads per device: the catalog lists x86 and x64 cabs with equal titles and dates.
- **Usable hits:** titles naming Windows 10/11 first, then "... and later". Windows 7/8-only rows are dropped.
- **Files packed in a cab named by `SourceDisksNames`, or under a compressed name (`x.dl_`), count as present.** The cab is not opened for this check; the Microsoft signature covers it.
- **The .cat must cover every INF** (flat SHA-1 or SHA-256 of the file inside the signed content, read with `AsnReader`: no new package). Checked on a dev PC's DriverStore: 118 of 118 packages pass. Other files are not hashed here; Windows checks them when it installs.
- **An archive whose top has no INF** gives the one folder directly holding a printer/scanner INF; several = refused.
- **A server older than 3b stored the signed header but dropped `Drivers` from the body**: `ServerVault` takes them from the signed header when loading, never on a push. Update the server before releasing a newer client.
- **Visibility is not bent for a linked scan app**: the admin is told when Cán bộ đơn vị cannot see it, the client notes it in the `driver-install` entry.
- **`USB\Class_*` IDs are never searched or matched**: a class driver would be offered to every printer.

## Facts checked on the real Microsoft Update Catalog (2026-12-12, nothing executed)
- Fetched and passed every check: Canon LiDE 110, LiDE 120, HP P1505n.
- No hits by name: Canon LBP2900, Canon LBP6030, Epson L3150, HP LaserJet Pro M12a. These need the vendor driver and "Thêm driver…".
- The Version cell reads "n/a" for drivers. `USBPRINT\X` finds nothing while the bare `X` does; a real printer should report both IDs, which item 13 must confirm.

## Deferred (feature)
- Vendor-signed drivers by adding the vendor certificate to clients (way b of the spec): only if the missing-driver list shows the need.
- Dropping x86/ARM64 files from a package; background install on plug-in; network and shared printers; driver uninstall.

## Deferred (minor)
- Updater: the host allowlist is not applied to redirects (signatures are still checked); an HTTP failure on one ID ends that device; `USBPRINT\X` is not retried as the bare `X`; import cannot re-check the wanted ID.
- `DriverInfo.Name` is the driver's first model, which can differ from the device (LiDE 110 shows "Canon MX320 ser").
- `DriverCheck`: the compressed name is wrong for extensions under 3 characters; no guard on the extracted size; the copy follows junctions.
- Devices: the scan part of a multifunction printer usually shows a placeholder name; `Win32_PnPSignedDriver` is slow (runs in the background); a failed scan keeps the old rows.
- A webcam with PnP class Image may be listed as a scanner.
- ConfigManager error codes other than 28 / -1 count as installed: decide after the hardware test.
- Admin tabs: ticks are lost when the logs reload.
- Packager `remove-package` of a `drv-` id leaves its `DriverInfo`.
- Two windows can log the same device twice on one day.
- An admin app older than 3b saving the folder vault drops `Catalog.Drivers`; the hidden packages stay. Keep admin PCs on the same version.

- From the re-review of the fix wave (2026-12-12):
  - a 1000-entry page of driver reports can be 1–3 MB (estimate) under the unchanged 30 s limit: an admin on a very slow link could time out;
  - the first server start after the upgrade builds the log index; the guide's `setup` step does it before `Start-Service`, replacing only the exe does not;
  - the log note for a linked scan app says the account cannot see it, also when the app was deleted from the vault.

## User decisions
- 2026-12-09: install on one click ("Cài ngay"), no background service; only Microsoft-signed drivers; no "Hiện" switch for drivers.
- 2026-12-10: never take driver files from clients. Approved plan 3b and mockups 1–5; added "Số máy đã cài" per driver and the driver figures on Tổng quan.
