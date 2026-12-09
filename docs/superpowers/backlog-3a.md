# Plan 3a — rulings, deferred findings

Carried from the SDD ledger (2026-12-08 to 2026-12-09). Plan: `plans/2026-12-08-secureinstaller-capnhat-3a.md` (Tasks 1–8 plus addendum Task 9). Spec: `specs/2026-12-08-secureinstaller-capnhat-design.md`. Range dbe6a51..912e9a5. The final whole-plan review found no Critical issue; its Important findings are fixed in 4306540.

## Gate before any test build or release
- Unchanged: the VM pass of `backlog-server-2d.md` (`docs/e2e-server-checklist.md`).
- New VM items, not yet run: `docs/e2e-checklist.md` item 30. It covers a real MSI upgrade with `UninstallBelow`: the old version is removed first, a failed removal stops the install, and the leftover and version-mismatch notes are written. Also to check on the VM:
  - an offline admin PC whose root store is missing the root (`ImportSkipChainUntrusted`, the real WinVerifyTrust code);
  - a winget `portable` item installed as a zip package.

## Rulings made during execution
- **Ruling R1: UpgradeRunner removes only rows found by each version's detect rule.**
  - The detect rule here means the name rule or ProductCode, never the name fallback or the install marker. A wrong row would be uninstalled on every machine.
  - Cost: an earlier version that only an UpgradeCode can find is not removed (UpgradeCode matching is deferred).
- **Ruling R2: leftover notes cover only Older rows.**
  - Newer or Incomparable rows with a DisplayVersion are logged as `UpdateVersionMismatch`, and rows without a version are not logged.
  - Cost: none in the UI; the notes go to the log only.
- **Ruling R3: `UninstallBelow` is set automatically only when the change is MSI to MSI.**
  - Both the new file and the newest stored version must be MSI, and the UpgradeCodes read from the files must differ. A claim in the zip is ignored, and winget ARP data is taken from the picked installer.
  - Cost: an exe vendor that changes its product line needs the admin to set the rule by hand in the editor.
- **Ruling R4: adding a program can drift from the winget hash.**
  - In the add dialog only (`confirming`), a file whose SHA differs from the winget manifest is accepted when its signature is valid and its version is not older. The dialog shows an orange line, "Tệp khác bản winget liệt kê (…) — chỉ xác minh bằng chữ ký", plus the winget publisher.
  - Every later download needs the confirmed signer.
  - Cost: on the first add, trust rests on the CA-issued signer that the admin confirms.
- **Ruling R5: a signer change is never silent.**
  - Re-adding a watched program with a different signer is blocked; the only way is to remove it and add it again.
  - On the admin side, a change needs "Đổi hãng ký…" (Task 9). The new signer is read from a validly signed file, the admin ticks a confirmation, every version is updated in one save, and a `signer-change` log entry is written.
  - An unsigned program whose file is now signed gets pinned to that signer, which is stricter.
- **Ruling R6: a manual update source is stored as null.** The editor sends "manual", and VaultAdmin normalises it after the inherit step. An ordinary save therefore does not change the server entry hash, and switching from external or pinned to Tải tay still clears the old value.
- **Ruling R7: winget `portable` becomes a single-file zip package.** The single exe is wrapped in a zip, the signature is checked on that exe, and the target is `%ProgramFiles%\<name>`.
- **Ruling R8: the Updater references `Installer.App` for its theme.** This is marked with a `shortcut:` comment; split it into a shared library when a third app needs the theme.

## Deferred (minor)
- UpgradeRunner does not match earlier versions by UpgradeCode (spec §5.3). Pruning keeps one earlier version, so a version two or more back that only a ProductCode can find is not seen either.
- A revoked or invalid signature on a reused winget file deletes that `LastFile`; Tải về fetches it again.
- Zip links:
  - A zip link is recognised by its `.zip` ending and downloaded twice, once to list it and once to fetch it (`shortcut:` comment).
  - A zip served without that ending is refused.
  - A zip link without `#entry` is refused.
- Resume and partial downloads:
  - A 206 response with a `*` total skips the final length check (unsigned url items only).
  - A 206 response without an ETag restarts each time.
  - There are no tests for a 416 response or for a 206 without Content-Range.
- Signatures:
  - The msix signature of `source2.msix` is not checked; only TLS protects it.
  - The signer is compared on the leaf certificate's CN and O only.
- Non-network errors in the Updater (disk full, a locked file) still show the English `ex.Message`.
- An older admin exe saving the catalog in folder mode drops the four new fields. An external package would then show "Cần cập nhật" again. The fix is to keep admin PCs on the same version.
- Older clients fail the entry-hash check on entries that carry the new fields. Self-update before login covers this.
- Mapping dialog:
  - "Nhập" is enabled with every row unticked.
  - The combo shows names only, so two packages with the same name look alike.
- Updater export compares versions only. A url file with a new SHA but the same version needs "Xuất lại".

## User decisions
- User 2026-12-08: approved the five-source model, the design, and plan 3a (subagent-driven). Kaspersky is updated by KSC and is never touched by SecureInstaller (source `external`).
- User 2026-12-09: approved the Task 7 mockups and PNGs, the button in the top toolbar, the fields under "Nâng cao", and the strings `ImportSkipNoVersion`, `ImportSkipUnmapped` and the `BadUninstallBelow` message.
- User 2026-12-09: approved the Task 8 mockups and PNGs 5–10 and every new Updater string, including the re-add signer block, the drift disclosure and the Vietnamese download errors.
- User 2026-12-09: approved `ImportSkipChainUntrusted` and the Task 9 "Đổi hãng ký…" design and PNGs 11–13.
- User 2026-12-09: deferred until after the server test (memory `deferred-after-server-test`):
  - the computer-name duplicate check, also against Chờ duyệt;
  - parallel install preparation;
  - the minimised queue card.
