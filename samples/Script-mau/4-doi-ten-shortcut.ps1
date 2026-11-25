# SCRIPT SAU KHI CÀI: đổi TÊN HIỂN THỊ của shortcut ngoài Desktop.
# Tìm shortcut theo file .exe mà nó trỏ tới (bỏ qua đuôi _x64), hoặc theo tên shortcut hiện tại.
# Cách dùng: sửa các dòng dưới, dán vào ô "Script sau khi cài".
# Mọi bước được in ra: xem trong Nhật ký / chi tiết lỗi của lần cài để biết script đã làm gì.

$exe     = "TenPhanMem.exe"      # tên file .exe trong ô Target của shortcut (để "" nếu không dùng)
$oldName = ""                    # HOẶC tên shortcut hiện tại ngoài Desktop, ví dụ "QLVB 2024" (để "" nếu không dùng)
$newName = "Tên tôi muốn"        # tên muốn hiện ngoài Desktop

$sh = New-Object -ComObject WScript.Shell
$dirs = @("C:\Users\Public\Desktop") +
        (Get-ChildItem "C:\Users\*\Desktop" -Directory -ErrorAction SilentlyContinue).FullName +
        (Get-ChildItem "C:\Users\*\OneDrive*\Desktop" -Directory -ErrorAction SilentlyContinue).FullName
$done = 0
# Một số bộ cài tạo shortcut chậm vài giây sau khi đã báo xong: thử lại tối đa 60 giây.
for ($lan = 1; $lan -le 30 -and $done -eq 0; $lan++) {
  if ($lan -gt 1) { Start-Sleep -Seconds 2 }
foreach ($d in ($dirs | Select-Object -Unique)) {
    @(Get-ChildItem $d -Filter *.lnk -ErrorAction SilentlyContinue) | ForEach-Object {   # @(): list first, then rename
        $t = $sh.CreateShortcut($_.FullName).TargetPath
        $ten = if ($t) { Split-Path $t -Leaf } else { "" }
        $khop = ($exe -and ($ten -ieq $exe -or ($ten -replace '_(x64|64x)\.exe$', '.exe') -ieq $exe)) -or
                ($oldName -and $_.BaseName -ieq $oldName)
        if (!$khop) { return }
        $dest = Join-Path $d "$newName.lnk"
        if ($_.FullName -ieq $dest) { Write-Output "Đã đúng tên: $dest"; $done++; return }
        Remove-Item -LiteralPath $dest -Force -ErrorAction SilentlyContinue
        Rename-Item -LiteralPath $_.FullName -NewName "$newName.lnk" -ErrorAction Stop
        Write-Output "Đã đổi: $($_.FullName) -> $dest"
        $done++
    }
}
}
if ($done -eq 0) {
    Write-Output "Không thấy shortcut nào khớp (exe='$exe', tên cũ='$oldName'). Đã tìm trong: $($dirs -join '; ')"
    exit 1     # báo lỗi để thấy ngay trên màn hình cài đặt
}
exit 0
