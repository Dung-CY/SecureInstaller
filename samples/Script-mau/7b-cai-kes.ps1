# CÀI HOẶC NÂNG CẤP KASPERSKY ENDPOINT SECURITY (KES) - dùng làm FILE CÀI của một gói.
# Gói: File cài = file này. "Thêm thư mục" = kes (thư mục bộ cài KES gốc, có kes_win.msi). Thời gian chờ từ 3600 giây.
# Cài sau gói Network Agent. KES từ 12.1 đã có sẵn phần phát hiện tấn công nên không cài Kaspersky Endpoint Agent nữa.
#   - chưa có                         -> cài mới
#   - cũ nhưng bộ cài nâng cấp được   -> nâng cấp đè lên, không gỡ
#   - quá cũ (KES 14.2 chỉ nhận 12.3 trở lên) -> GỠ KES cũ rồi cài ngay bản mới; Network Agent giữ nguyên
#   - bằng hoặc mới hơn               -> bỏ qua, không báo lỗi
# Trước khi gỡ, bộ cài mới phải đọc được. Gỡ không được thì máy giữ KES cũ. Gỡ xong mà cài mới lỗi thì báo
# "MAY DANG KHONG CO KASPERSKY" để quản trị xử lý ngay (dòng này hiện cho người dùng và vào tab Lỗi).
# Máy có mật khẩu bảo vệ Kaspersky thì không gỡ được bằng script.

$ksn = 1      # 1 = tham gia Kaspersky Security Network (gửi dữ liệu mối đe dọa lên đám mây Kaspersky), 0 = không
# SKIPPRODUCTCHECK=1 (quản trị chọn, 15/12/2026): bộ cài không dừng vì phần mềm trong danh sách xung đột của Kaspersky.

$ErrorActionPreference = "Stop"

# KES cũ nhất mà bộ cài KES $ban nâng cấp đè được (tài liệu Kaspersky, mục "Updating from a previous version").
function Get-CuNhat([version]$ban) {
    if ($ban -ge [version]"14.2") { [version]"12.3" } elseif ($ban -ge [version]"14.0") { [version]"12.1" } else { [version]"11.10" }
}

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

$file = Join-Path $PSScriptRoot "kes\kes_win.msi"
if (-not (Test-Path -LiteralPath $file)) { Stop-Loi "goi thieu file kes\kes_win.msi" }
try { $moi = Get-BoCai $file } catch { Stop-Loi "khong doc duoc kes\kes_win.msi trong goi, bo cai bi hong. May giu nguyen" }
$cu = Get-DaCai "^Kaspersky\s+Endpoint\s+Security"
Write-Output ("KES: may co {0}, bo cai {1}" -f $(if ($cu) { $cu.Ban } else { "chua cai" }), $moi.Ban)
if ($cu -and $cu.Ban -ge $moi.Ban) { Write-Output "KES: bo qua, may da co ban $($cu.Ban)"; exit 0 }

$daGo = $false
$khoiDongLai = $false
if ($cu -and $cu.Ban -lt (Get-CuNhat $moi.Ban)) {
    Write-Output "KES: $($moi.Ban) khong nang cap thang tu $($cu.Ban), go KES $($cu.Ban) roi cai ngay ban moi"
    $ma = Invoke-Msi "/x $($cu.Ma) /qn /norestart"
    if ($ma -in 3010, 1641) { $khoiDongLai = $true }
    elseif ($ma -ne 0) { Stop-Loi "khong go duoc KES cu (ma $ma), may van con KES $($cu.Ban). Kiem tra mat khau bao ve Kaspersky" }
    $daGo = $true; $cu = $null
}

Write-Output "KES: $(if ($cu) { "nang cap $($cu.Ban) len" } else { "cai moi" }) $($moi.Ban)"
$ma = Install-Msi "KES" $file "EULA=1 PRIVACYPOLICY=1 KSN=$ksn SKIPPRODUCTCHECK=1" $cu $moi
if ($ma -in 3010, 1641) { $khoiDongLai = $true }
elseif ($ma -ne 0) {
    if ($daGo) { Stop-Loi "MAY DANG KHONG CO KASPERSKY: da go KES cu nhung cai KES $($moi.Ban) loi (ma $ma). Khoi dong lai may roi cai lai goi nay ngay" }
    Stop-Loi "KES bao ma $ma. Khoi dong lai may roi cai lai; van loi thi gui file log trong ProgramData\SecureInstaller\logs\msi"
}
if ($khoiDongLai) { Write-Output "Xong. Can khoi dong lai may."; exit 3010 }
Write-Output "Xong."
exit 0
