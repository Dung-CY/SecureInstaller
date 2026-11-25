# SCRIPT SAU KHI CÀI: chép GHI ĐÈ cả một thư mục đi kèm vào thư mục phần mềm vừa cài.
# Cách dùng: thêm thư mục vào "File đi kèm" -> "Thêm thư mục", sửa 3 dòng dưới, dán vào ô "Script sau khi cài".

$src  = Join-Path $PSScriptRoot "..\installer\BanVa"     # BanVa = tên thư mục đi kèm
$dst  = "C:\Program Files\TenPhanMem"                    # thư mục phần mềm vừa cài
$proc = "TenPhanMem"                                     # tên file .exe của phần mềm, bỏ đuôi .exe

if (!(Test-Path $src)) { Write-Error "Không thấy thư mục đi kèm: $src"; exit 1 }
if (!(Test-Path $dst)) { Write-Error "Chưa thấy thư mục cài: $dst"; exit 1 }
Get-Process -Name $proc -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2
# /IS /IT: ghi đè cả file giống hệt; /A-:R bỏ thuộc tính chỉ-đọc của file chép sang
robocopy $src $dst /E /IS /IT /A-:R /R:2 /W:2 /NFL /NDL /NJH /NJS | Out-Null
if ($LASTEXITCODE -ge 8) { Write-Error "Chép đè lỗi (robocopy $LASTEXITCODE)"; exit 1 }
exit 0
