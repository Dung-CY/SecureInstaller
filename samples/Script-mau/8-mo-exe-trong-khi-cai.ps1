# SCRIPT TRƯỚC KHI CÀI: mở một file .exe đi kèm và để nó chạy SONG SONG trong lúc bộ cài chạy
# (ví dụ công cụ phải mở cùng lúc với bộ cài). Script không chờ file đó đóng.
# Cách dùng: thêm file .exe vào "File đi kèm", sửa dòng $ten, dán vào ô "Script trước khi cài".
# Muốn mở SAU khi cài xong thì dán vào ô "Script sau khi cài".

$ErrorActionPreference = "Stop"   # lỗi ở bước nào cũng dừng và báo "Script trước khi cài lỗi"
$ten = "TenFile.exe"     # tên file .exe đã thêm ở "File đi kèm" (ghi đúng cả đuôi)
$thamSo = ""             # tham số cho file đó nếu cần, ví dụ "/silent"

# File đi kèm nằm ở thư mục installer cạnh thư mục script. Thư mục này bị xóa khi cài xong,
# nên chép file ra chỗ khác trước rồi mới mở (file đang chạy thì không xóa được).
$src = Join-Path $PSScriptRoot "..\installer\$ten"
if (!(Test-Path -LiteralPath $src)) { Write-Error "Không thấy $ten trong File đi kèm"; exit 1 }
$dir = Join-Path $env:TEMP "SecureInstaller-chay-kem"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$exe = Join-Path $dir $ten
Copy-Item -LiteralPath $src -Destination $exe -Force
if ($thamSo) { Start-Process -FilePath $exe -ArgumentList $thamSo -WorkingDirectory $dir }
else { Start-Process -FilePath $exe -WorkingDirectory $dir }
Write-Output "Đã mở $exe"
exit 0
