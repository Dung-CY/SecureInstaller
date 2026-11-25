# SCRIPT SAU KHI CÀI: bung file .zip đi kèm và GHI ĐÈ vào thư mục phần mềm vừa cài.
# Cách dùng: thêm file .zip vào "File đi kèm" của gói, sửa 3 dòng dưới, dán vào ô "Script sau khi cài".
# Luôn ghi đè (kể cả file chỉ-đọc); file đang bị khóa -> báo lỗi "Script sau khi cài lỗi".

$ErrorActionPreference = "Stop"
$zip  = Join-Path $PSScriptRoot "..\installer\BanVa.zip"   # tên file zip đi kèm
$dst  = "C:\Program Files\TenPhanMem"                      # thư mục phần mềm vừa cài
$proc = "TenPhanMem"                                       # tên file .exe của phần mềm, bỏ đuôi .exe

if (!(Test-Path $zip)) { Write-Error "Không thấy file đi kèm: $zip" }
if (!(Test-Path $dst)) { Write-Error "Chưa thấy thư mục cài: $dst" }
Get-Process -Name $proc -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2

Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = [IO.Path]::GetFullPath($dst).TrimEnd('\') + '\'
$z = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($e in $z.Entries) {
        $out = [IO.Path]::GetFullPath((Join-Path $dst $e.FullName))
        if (!$out.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { continue }   # bỏ đường dẫn trỏ ra ngoài thư mục
        if ($e.Name -eq "") { New-Item -ItemType Directory -Force $out | Out-Null; continue }
        New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
        if (Test-Path $out) { (Get-Item $out -Force).IsReadOnly = $false }              # luôn ghi đè, kể cả file chỉ-đọc
        [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $out, $true)
    }
} finally { $z.Dispose() }
exit 0
