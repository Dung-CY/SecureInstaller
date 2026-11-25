# SCRIPT SAU KHI CÀI cho UniKey (bản chạy trực tiếp, không có bộ cài).
# Gói: file cài = UniKey.zip (nén thư mục UniKey), Thư mục cài = C:\Program Files\UniKey.
# Đặt UniKey tự chạy với quyền quản trị mỗi khi đăng nhập (gõ được tiếng Việt cả trong phần mềm chạy quyền quản trị).
# Dùng kèm 6-unikey-go-cai.ps1 ở ô "Script gỡ".

$exe = "C:\Program Files\UniKey\UniKeyNT.exe"
if (!(Test-Path $exe)) { Write-Error "Không thấy $exe"; exit 1 }
$a = New-ScheduledTaskAction -Execute $exe
$t = New-ScheduledTaskTrigger -AtLogOn
$p = New-ScheduledTaskPrincipal -GroupId "S-1-5-32-545" -RunLevel Highest     # nhóm Users, không phụ thuộc ngôn ngữ Windows
$s = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
Register-ScheduledTask -TaskName "UniKey" -Action $a -Trigger $t -Principal $p -Settings $s -Force | Out-Null
Start-ScheduledTask -TaskName "UniKey"
exit 0
