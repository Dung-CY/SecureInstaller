# CÀI HOẶC NÂNG CẤP KASPERSKY (Network Agent + KES + Endpoint Agent) - dùng làm FILE CÀI của một gói.
# Gói: File cài = file này. "Thêm thư mục" = kes và kea; "File đi kèm" = networkagent.msi
# (giữ nguyên cấu trúc như thư mục bộ cài gốc). Đặt "Thời gian chờ" của gói từ 3600 giây trở lên.
#
# Với từng phần mềm, script xem máy đang có bản nào rồi mới làm:
#   - chưa có            -> cài mới
#   - cũ hơn bộ cài      -> nâng cấp đè lên, không gỡ
#   - bằng hoặc mới hơn  -> bỏ qua, không báo lỗi
#   - KES quá cũ         -> dừng trước khi đụng vào máy, báo lý do
# KES 14.2 không nâng cấp thẳng được từ 12.1 và 12.2: thêm thư mục "kes-trung-gian" (bộ cài KES 12.12 hoặc 14.1, có
# kes_win.msi bên trong). Máy quá cũ được nâng lên bản trung gian trước; khởi động lại rồi cài lại gói là lên bản mới.
# Kaspersky Endpoint Agent không dùng chung được với KES 12.1 trở lên (KES đã có sẵn phần này): tự bỏ qua.
# Script không bao giờ tự gỡ Kaspersky. Lỗi thì in đoạn log của bộ cài ra Nhật ký.

$server = "192.168.1.10"     # địa chỉ máy chủ Kaspersky Security Center

$ErrorActionPreference = "Stop"

# KES cũ nhất mà bộ cài KES $ban nâng cấp đè được (tài liệu Kaspersky, mục "Updating from a previous version").
function Get-CuNhat([version]$ban) {
    if ($ban -ge [version]"14.2") { [version]"12.3" } elseif ($ban -ge [version]"14.0") { [version]"12.1" } else { [version]"11.10" }
}

#region may
# Bản đang có trên máy: @{ Ban; Ma } (Ma = mã sản phẩm MSI), $null nếu chưa cài.
function Get-DaCai($mau) {
    $khoa = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    Get-ChildItem $khoa -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -like "{*}" } | ForEach-Object {
        if ($_.GetValue("DisplayName") -match $mau -and $_.GetValue("DisplayVersion") -match "^\d+(\.\d+){1,3}$") {
            @{ Ban = [version]$_.GetValue("DisplayVersion"); Ma = $_.PSChildName }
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

$ds = @(
    @{ Ten = "Network Agent"; File = "networkagent.msi"; Mau = "^Kaspersky.*Network Agent"; ThamSo = "EULA=1 SERVERADDRESS=$server" },
    @{ Ten = "KES"; File = "kes\kes_win.msi"; Mau = "^Kaspersky Endpoint Security"; ThamSo = "EULA=1 KSN=1 PRIVACYPOLICY=1 SKIPPRODUCTCHECK=1" },
    @{ Ten = "Endpoint Agent"; File = "kea\endpointagent.msi"; Mau = "^Kaspersky Endpoint Agent"; ThamSo = "EULA=1 PRIVACYPOLICY=1" }
)

# 1. Xem hết trước, chưa đụng gì vào máy
foreach ($p in $ds) {
    $p.Duong = Join-Path $PSScriptRoot $p.File
    $p.Cu = Get-DaCai $p.Mau
    if (Test-Path -LiteralPath $p.Duong) {
        try { $p.Moi = Get-BoCai $p.Duong } catch { Stop-Loi "khong doc duoc $($p.File) trong goi, bo cai bi hong" }
    }
    elseif ($p.Ten -ne "Endpoint Agent") { Stop-Loi "goi thieu file $($p.File)" }
    Write-Output ("{0}: may co {1}, bo cai {2}" -f $p.Ten, $(if ($p.Cu) { $p.Cu.Ban } else { "chua cai" }), $(if ($p.Moi) { $p.Moi.Ban } else { "khong co" }))
}
$kes = $ds[1]
$trungGian = $false
if ($kes.Cu -and $kes.Cu.Ban -lt $kes.Moi.Ban -and $kes.Cu.Ban -lt (Get-CuNhat $kes.Moi.Ban)) {
    $tg = Join-Path $PSScriptRoot "kes-trung-gian\kes_win.msi"
    $banTg = if (Test-Path -LiteralPath $tg) { Get-BoCai $tg }
    if (-not $banTg -or $kes.Cu.Ban -ge $banTg.Ban -or $kes.Cu.Ban -lt (Get-CuNhat $banTg.Ban)) {
        Stop-Loi "KES $($kes.Cu.Ban) khong nang cap thang len $($kes.Moi.Ban) duoc, can KES $(Get-CuNhat $kes.Moi.Ban) tro len. Bao quan tri them ban trung gian vao goi, hoac go KES cu roi cai lai"
    }
    Write-Output "KES: len ban trung gian $($banTg.Ban) truoc"
    $kes.Duong = $tg; $kes.Moi = $banTg; $trungGian = $true
}
$kesSau = if ($kes.Cu -and $kes.Cu.Ban -gt $kes.Moi.Ban) { $kes.Cu.Ban } else { $kes.Moi.Ban }

# 2. Cài hoặc nâng cấp
$khoiDongLai = $false
foreach ($p in $ds) {
    if ($p.Ten -eq "Endpoint Agent" -and $kesSau -ge [version]"12.1") { Write-Output "Endpoint Agent: bo qua, KES $kesSau da co san"; continue }
    if (-not $p.Moi) { Write-Output "$($p.Ten): bo qua, goi khong co bo cai"; continue }
    if ($p.Cu -and $p.Cu.Ban -ge $p.Moi.Ban) { Write-Output "$($p.Ten): bo qua, may da co ban $($p.Cu.Ban)"; continue }

    $log = Join-Path $env:ProgramData ("SecureInstaller\logs\msi\kaspersky-" + $p.Ten.Replace(" ", "") + ".log")
    New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
    $thamSo = "/i `"$($p.Duong)`" $($p.ThamSo) /qn /norestart /l*v `"$log`""
    # Cùng mã sản phẩm mà khác bản: thiếu hai tham số này thì Windows báo lỗi 1638.
    if ($p.Cu -and $p.Cu.Ma -eq $p.Moi.Ma) { $thamSo += " REINSTALL=ALL REINSTALLMODE=vomus" }
    Write-Output "$($p.Ten): $(if ($p.Cu) { "nang cap $($p.Cu.Ban) len" } else { "cai moi" }) $($p.Moi.Ban)"
    $ma = Invoke-Msi $thamSo
    if ($ma -in 3010, 1641) { $khoiDongLai = $true }
    elseif ($ma -ne 0) {
        if (Test-Path -LiteralPath $log) {
            $dong = @(Get-Content -LiteralPath $log)
            $hong = ($dong | Select-String "Return value 3" | Select-Object -First 1).LineNumber
            if ($hong) { $dong[([Math]::Max(0, $hong - 12))..($hong - 1)] | ForEach-Object { $_.Substring(0, [Math]::Min(250, $_.Length)) } }
        }
        Stop-Loi ("{0} bao ma {1}{2}. Khoi dong lai may roi cai lai; van loi thi gui file {3}" -f $p.Ten, $ma, $(
            switch ($ma) { 1618 { " (dang co bo cai khac chay)" } 1625 { " (bi chinh sach chan)" } 1638 { " (may da co ban khac)" } 1603 { " (loi chung, co the do khac ngon ngu voi ban cu)" } }), $log)
    }
    Remove-Item -LiteralPath $log -ErrorAction SilentlyContinue
}
if ($trungGian) { Write-Output "Da len KES trung gian. Khoi dong lai may roi cai goi nay lan nua de len ban moi."; exit 3010 }
if ($khoiDongLai) { Write-Output "Xong. Can khoi dong lai may."; exit 3010 }
Write-Output "Xong."
exit 0
