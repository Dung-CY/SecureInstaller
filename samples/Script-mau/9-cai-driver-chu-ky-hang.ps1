# NẠP DRIVER MÁY IN/MÁY SCAN CHỈ CÓ CHỮ KÝ CỦA HÃNG (không có chữ ký Microsoft) - dùng làm FILE CÀI của một gói.
# Gói: File cài = file này. "Thêm thư mục" = driver (bên trong có .inf, .cat và các tệp của driver, đã bung sẵn).
#
# Windows chỉ nạp im lặng khi tin hãng ký. Script cho tin đúng chữ ký ghi dưới đây trong lúc nạp, xong thì gỡ ra.
# Chữ ký khác, hỏng hoặc tệp bị sửa thì dừng, không nạp. Cắm máy in trước hay sau khi cài đều được.
# Lấy dấu vân tay: (Get-AuthenticodeSignature <tệp .cat>).SignerCertificate | Format-List Subject, Thumbprint

$vanTay = "THAY-BANG-DAU-VAN-TAY"     # chữ ký của hãng trên tệp .cat

$ErrorActionPreference = "Stop"
$microsoft = "CN=Microsoft Windows Hardware Compatibility Publisher, *"
$thuMuc = Join-Path $PSScriptRoot "driver"

# 1. Kiểm chữ ký của mọi tệp .cat trước khi đụng vào máy
$hang = $null
$cat = @(Get-ChildItem -LiteralPath $thuMuc -Recurse -Filter *.cat)
if (-not $cat) { Write-Output "Không thấy tệp .cat trong thư mục driver."; exit 1 }
foreach ($c in $cat) {
    $ky = Get-AuthenticodeSignature -LiteralPath $c.FullName
    $ten = $ky.SignerCertificate.Subject
    if ($ky.Status -ne "Valid") { Write-Output "$($c.Name): chữ ký không hợp lệ ($($ky.Status))."; exit 1 }
    if ($ky.SignerCertificate.Thumbprint -eq $vanTay) { $hang = $ky.SignerCertificate }
    elseif ($ten -notlike $microsoft) { Write-Output "$($c.Name): ký bởi $ten, không đúng hãng đã ghi trong script."; exit 1 }
}

# 2. Nạp driver
$kho = New-Object Security.Cryptography.X509Certificates.X509Store "TrustedPublisher", "LocalMachine"
$kho.Open("ReadWrite")
$daThem = $false
$khoiDong = $false
try {
    if ($hang -and -not $kho.Certificates.Find("FindByThumbprint", $vanTay, $false).Count) { $kho.Add($hang); $daThem = $true }
    foreach ($inf in Get-ChildItem -LiteralPath $thuMuc -Recurse -Filter *.inf) {
        $ra = & "$env:SystemRoot\System32\pnputil.exe" /add-driver $inf.FullName /install
        $ma = $LASTEXITCODE
        # 0 = xong; 259 = đã có sẵn hoặc chưa cắm máy; 3010 = cần khởi động lại
        if ($ma -notin 0, 259, 3010) { Write-Output "$($inf.Name): Windows không nhận driver (mã $ma)."; Write-Output $ra; exit 1 }
        if ($ma -eq 3010) { $khoiDong = $true }
        Write-Output "$($inf.Name): đã nạp."
    }
}
finally {
    if ($daThem) { $kho.Remove($hang) }
    $kho.Close()
}
if ($khoiDong) { exit 3010 }
exit 0
