# SCRIPT SAU KHI CÀI: sửa shortcut có ô Target trỏ tới "...\TenFile_x64.exe" (hoặc _64x.exe) không tồn tại
# thành "...\TenFile.exe" có thật — giống việc xóa "_x64" trong Properties bằng tay.
# Chỉ sửa khi file _x64 KHÔNG có và file không _x64 CÓ thật, nên không làm hỏng shortcut đúng.
# Dán nguyên vào ô "Script sau khi cài" (không cần sửa gì).

$sh = New-Object -ComObject WScript.Shell
$dirs = @("C:\Users\Public\Desktop", "C:\ProgramData\Microsoft\Windows\Start Menu\Programs") +
        (Get-ChildItem "C:\Users\*\Desktop" -Directory -ErrorAction SilentlyContinue).FullName
foreach ($d in $dirs) {
    Get-ChildItem $d -Filter *.lnk -Recurse -ErrorAction SilentlyContinue | ForEach-Object {
        $l = $sh.CreateShortcut($_.FullName)
        if ($l.TargetPath -match '_(x64|64x)\.exe$' -and !(Test-Path $l.TargetPath)) {
            $fixed = $l.TargetPath -replace '_(x64|64x)\.exe$', '.exe'
            if (Test-Path $fixed) {
                $l.TargetPath = $fixed
                if ($l.IconLocation -match '_(x64|64x)\.exe') { $l.IconLocation = $l.IconLocation -replace '_(x64|64x)\.exe', '.exe' }
                $l.Save()
            }
        }
    }
}
exit 0
