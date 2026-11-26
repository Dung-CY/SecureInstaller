# SCRIPT GỠ cho UniKey: tắt UniKey và xóa lịch tự chạy trước khi phần mềm xóa thư mục C:\Program Files\UniKey.

Get-Process UniKeyNT -ErrorAction SilentlyContinue | Stop-Process -Force
Unregister-ScheduledTask -TaskName "UniKey" -Confirm:$false -ErrorAction SilentlyContinue
exit 0
