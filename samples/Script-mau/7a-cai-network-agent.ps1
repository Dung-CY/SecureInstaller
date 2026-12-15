# CÀI HOẶC NÂNG CẤP KASPERSKY NETWORK AGENT - dùng làm FILE CÀI của một gói.
# Gói: File cài = file này (sửa dòng $server). "Thêm thư mục" = nagent: thư mục exec của gói Network Agent trên máy chủ KSC
# (KLSHARE\Packages\NetAgent_...\exec), có "Kaspersky Network Agent.msi" - không đổi tên file này (Kaspersky dặn).
# Dùng Network Agent cùng phiên bản với máy chủ KSC. Cài gói này TRƯỚC gói KES (bộ "Kaspersky": Network Agent rồi KES).
#   - chưa có            -> cài mới, nối vào máy chủ $server
#   - cũ hơn bộ cài      -> nâng cấp đè lên, không gỡ
#   - bằng hoặc mới hơn  -> bỏ qua, không báo lỗi

$server = "192.168.1.10"     # địa chỉ máy chủ Kaspersky Security Center

$ErrorActionPreference = "Stop"

#region may
# Bản đang có trên máy: @{ Ban; Ma } (Ma = mã sản phẩm MSI), $null nếu chưa cài. Bỏ qua mục ẩn (SystemComponent=1):
# KES 14.2 thêm ba mục ẩn mang số nội bộ 11.27.x. Tên của mục chính có dấu cách không ngắt (U+00A0) nên mẫu dùng \s.
function Get-DaCai($mau) {
    $khoa = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    # Network Agent hiện dưới khóa "InstallWIX_{mã}" (khóa "{mã}" của nó bị ẩn): lấy mã trong tên khóa.
    Get-ChildItem $khoa -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match "\{[0-9A-Fa-f-]{36}\}$" } | ForEach-Object {
        $ma = [regex]::Match($_.PSChildName, '\{[0-9A-Fa-f-]{36}\}$').Value
        if ($_.GetValue("SystemComponent") -ne 1 -and $_.GetValue("DisplayName") -match $mau -and $_.GetValue("DisplayVersion") -match "^\d+(\.\d+){1,3}$") {
            @{ Ban = [version]$_.GetValue("DisplayVersion"); Ma = $ma }
        }
    } | Sort-Object { $_.Ban } -Descending | Select-Object -First 1
}
# Bản của file .msi (chỉ đọc, không chạy).
function Get-BoCai($file) {
    $db = (New-Object -ComObject WindowsInstaller.Installer).OpenDatabase($file, 0)
    $gt = @{}
    foreach ($ten in "ProductVersion", "ProductCode") {
        $v = $db.OpenView("SELECT ``Value`` FROM ``Property`` WHERE ``Property`` = '$ten'"); $v.Execute()
        $gt[$ten] = $v.Fetch().StringData(1); $v.Close()
    }
    @{ Ban = [version]$gt.ProductVersion; Ma = $gt.ProductCode }
}
function Invoke-Msi($thamSo) { (Start-Process "$env:SystemRoot\System32\msiexec.exe" $thamSo -Wait -PassThru).ExitCode }
#endregion

# Dòng "LOI: ..." cuối cùng được SecureInstaller hiện thẳng cho người dùng.
function Stop-Loi($ly) { Write-Output "LOI: $ly"; exit 1 }

# Cài bằng msiexec, log vào ProgramData; lỗi thì in đoạn log quanh chỗ hỏng. Trả về mã thoát.
function Install-Msi($ten, $file, $thamSoRieng, $cu, $moi) {
    $log = Join-Path $env:ProgramData ("SecureInstaller\logs\msi\kaspersky-" + $ten.Replace(" ", "") + ".log")
    New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
    $thamSo = "/i `"$file`" $thamSoRieng /qn /norestart /l*v `"$log`""
    # Cùng mã sản phẩm mà khác bản: thiếu hai tham số này thì Windows báo lỗi 1638.
    if ($cu -and $cu.Ma -eq $moi.Ma) { $thamSo += " REINSTALL=ALL REINSTALLMODE=vomus" }
    $ma = Invoke-Msi $thamSo
    if ($ma -in 0, 3010, 1641) { Remove-Item -LiteralPath $log -ErrorAction SilentlyContinue; return $ma }
    if (Test-Path -LiteralPath $log) {
        $dong = @(Get-Content -LiteralPath $log)
        $hong = ($dong | Select-String "Return value 3" | Select-Object -First 1).LineNumber
        if ($hong) { $dong[([Math]::Max(0, $hong - 12))..($hong - 1)] | ForEach-Object { Write-Host $_.Substring(0, [Math]::Min(250, $_.Length)) } }
    }
    Write-Host ("{0} bao ma {1}{2}. File log: {3}" -f $ten, $ma, $(
        switch ($ma) { 1618 { " (dang co bo cai khac chay)" } 1625 { " (bi chinh sach chan)" } 1638 { " (may da co ban khac)" } 1603 { " (loi chung, co the do khac ngon ngu voi ban cu)" } }), $log)
    $ma
}

$file = Join-Path $PSScriptRoot "nagent\Kaspersky Network Agent.msi"
if (-not (Test-Path -LiteralPath $file)) { Stop-Loi "goi thieu file nagent\Kaspersky Network Agent.msi" }
try { $moi = Get-BoCai $file } catch { Stop-Loi "khong doc duoc Kaspersky Network Agent.msi trong goi, bo cai bi hong" }
$cu = Get-DaCai "^Kaspersky.*Network\s+Agent"
Write-Output ("Network Agent: may co {0}, bo cai {1}" -f $(if ($cu) { $cu.Ban } else { "chua cai" }), $moi.Ban)
if ($cu -and $cu.Ban -ge $moi.Ban) { Write-Output "Network Agent: bo qua, may da co ban $($cu.Ban)"; exit 0 }

Write-Output "Network Agent: $(if ($cu) { "nang cap $($cu.Ban) len" } else { "cai moi" }) $($moi.Ban)"
$ma = Install-Msi "Network Agent" $file "EULA=1 SERVERADDRESS=$server LAUNCHPROGRAM=1" $cu $moi
if ($ma -in 3010, 1641) { Write-Output "Xong. Can khoi dong lai may."; exit 3010 }
if ($ma -ne 0) { Stop-Loi "Network Agent bao ma $ma. Khoi dong lai may roi cai lai; van loi thi gui file log trong ProgramData\SecureInstaller\logs\msi" }
Write-Output "Xong."
exit 0
