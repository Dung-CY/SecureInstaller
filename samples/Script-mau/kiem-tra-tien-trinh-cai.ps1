# KIỂM TRA BỘ CÀI CHẠY THẾ NÀO — chạy tay, KHÔNG gắn vào gói.
# Dùng khi một bộ cài chạy bằng cmd thì ngầm, nhưng cài qua SecureInstaller lại hiện giao diện.
# Cách dùng:
#   1. Bấm cài phần mềm đó trong SecureInstaller, ĐỂ NGUYÊN cửa sổ cài đang hiện (chưa bấm gì).
#   2. Chuột phải file này > Run with PowerShell (chọn Yes nếu Windows hỏi quyền quản trị).
#   3. Gửi file kiem-tra-tien-trinh-cai.txt ngoài Desktop chung cho người hỗ trợ.

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    exit
}
$out = "C:\Users\Public\Desktop\kiem-tra-tien-trinh-cai.txt"
$since = (Get-Date).AddMinutes(-15)
$all = Get-CimInstance Win32_Process
$byId = @{}; $all | ForEach-Object { $byId[[int]$_.ProcessId] = $_ }
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("Thời gian: $(Get-Date -Format 'dd/MM/yyyy HH:mm:ss')   Máy: $env:COMPUTERNAME")
$lines.Add("Các tiến trình bắt đầu trong 15 phút qua (bộ cài, msiexec và tiến trình con của SecureInstaller):")
$lines.Add("")
foreach ($p in ($all | Where-Object { $_.CreationDate -ge $since } | Sort-Object CreationDate)) {
    $parent = $byId[[int]$p.ParentProcessId]
    $chain = @(); $q = $p; $guard = 0
    while ($q -and $guard -lt 8) { $chain += $q.Name; $q = $byId[[int]$q.ParentProcessId]; $guard++ }
    $lienQuan = ($chain -match 'SecureInstaller|msiexec') -or ($p.Name -match 'setup|install|msiexec') -or ($p.ExecutablePath -match '\\SecureInstaller\\work\\|\\Temp\\')
    if (-not $lienQuan) { continue }
    $lines.Add("[$($p.CreationDate.ToString('HH:mm:ss'))] PID $($p.ProcessId)  $($p.Name)   (cha: $($parent.Name) PID $($p.ParentProcessId))")
    $lines.Add("    Đường dẫn: $($p.ExecutablePath)")
    $lines.Add("    Dòng lệnh: $($p.CommandLine)")
    $lines.Add("")
}
$lines | Out-File $out -Encoding utf8
$lines | ForEach-Object { Write-Host $_ }
Write-Host "`nĐã ghi: $out"
Read-Host "Nhấn Enter để đóng"
