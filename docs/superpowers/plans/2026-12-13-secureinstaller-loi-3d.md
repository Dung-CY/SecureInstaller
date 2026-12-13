# Plan 3d — Quản trị › Lỗi, "Đóng gói gửi hỗ trợ…"

**Goal:** the admin sees every error of every PC grouped by cause and saves the ticked ones to a zip that can be sent out for analysis.

**Approved by the user 2026-12-13:** mockups `mau-7-quan-tri-loi.png`, `mau-8-dong-goi-gui-ho-tro.png`, `mau-9-danh-dau-da-sua.png` (`D:\SecureInstaller-3.1-anh-duyet\13-12`). The log keeps the PC of each error; the tab and the zip carry **no machine information** (no PC, unit, account, serial, MAC, address, no machine count); the Windows version stays.

## Global constraints
- The program never sends the zip anywhere. No password, key, vault content or scan report in it.
- What the preview shows is exactly what the zip holds.
- Reporting never throws, never shows a box, and is bounded (3 per fault and run, 50 waiting).
- Nothing expected is an error: cancelled, server unreachable, session lost, messages meant for the user.

## Parts
1. **Core `Errors/ErrorReports`**: log action `app-error` (Detail = `AppError` JSON: kind, screen, type, text), `error-fixed` (marks). `LogEntry` gets `AppVersion`, `Windows`, `Excerpt` (null in old entries), stamped on failures by both repository sources. `ErrorReports.Group(entries, catalog, now, marksFrom)` → `ErrorRow` (title, sub, category, count, versions, Windows, last, state). Keys: app = exception type + first own method; install/uninstall = package, version, exit code, label; devices = model + problem.
2. **Core `Errors/Redact`**: masks known names (hosts, serials, accounts, units of the whole log and catalog) and patterns (user folders, UNC, URL hosts, IPv4 except known versions, IPv6, MAC, SID, e-mail, USB serials, MSI user/computer properties).
3. **Core `MsiLogExcerpt`**: the lines before the first "Return value 3" of a failed MSI log, at most 6,000 characters, in `LogEntry.Excerpt`.
4. **App**: `ErrorQueue` (`%LOCALAPPDATA%\SecureInstaller\loi-cho-gui.jsonl`): crashes, update errors and unexpected errors behind a generic message wait there and go to the log after the next login.
5. **Marks**: "Đã sửa ở bản X" — reports from a program ≥ X bring the row back as "Vẫn còn lỗi (v)"; "Đã sửa gói" — a report newer than the newest one the admin saw does. On a server only the admin's own marks count.
6. **App UI**: tab 10 "Lỗi (n)", `SupportPackViewModel`, `MarkFixedViewModel`.
