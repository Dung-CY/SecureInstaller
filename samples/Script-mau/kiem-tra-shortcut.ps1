# KIỂM TRA SHORTCUT — chạy tay trên máy đã cài phần mềm để xem vì sao đổi tên không được.
# Cách chạy: chuột phải file này > "Run with PowerShell".
# Kết quả hiện trên màn hình và ghi vào file kiem-tra-shortcut.txt ngoài Desktop chung — gửi file đó cho người hỗ trợ.

$exe = ""    # (tùy chọn) tên file .exe bạn đã ghi trong script đổi tên, ví dụ "QLVB.exe"

$out = "C:\Users\Public\Desktop\kiem-tra-shortcut.txt"
$lines = New-Object System.Collections.Generic.List[string]
function Ghi($s) { $lines.Add($s); Write-Host $s }

Ghi "Thời gian : $(Get-Date -Format 'dd/MM/yyyy HH:mm:ss')"
Ghi "Máy       : $env:COMPUTERNAME   Người chạy: $env:USERNAME"
Ghi "PowerShell: $($PSVersionTable.PSVersion)   Bảng mã: $([Text.Encoding]::Default.CodePage)"
Ghi ""

$sh = New-Object -ComObject WScript.Shell
$dirs = @("C:\Users\Public\Desktop") +
        (Get-ChildItem "C:\Users\*\Desktop" -Directory -ErrorAction SilentlyContinue).FullName +
        (Get-ChildItem "C:\Users\*\OneDrive*\Desktop" -Directory -ErrorAction SilentlyContinue).FullName
$dirs = $dirs | Select-Object -Unique
$found = 0
foreach ($d in $dirs) {
    Ghi "=== $d"
    Get-ChildItem $d -Filter *.lnk -ErrorAction SilentlyContinue | ForEach-Object {
        $l = $sh.CreateShortcut($_.FullName)
        $t = $l.TargetPath
        $tonTai = if ($t -and (Test-Path $t)) { "có" } else { "KHÔNG CÓ" }
        Ghi "  Tên hiển thị : $($_.BaseName)"
        Ghi "  Target       : $t   (file $tonTai)"
        if ($t -like "*\Windows\Installer\*") { Ghi "  !! Shortcut kiểu MSI: Target không phải file .exe thật -> phải đổi tên theo TÊN shortcut" }
        if ($exe) {
            $ten = Split-Path $t -Leaf
            $khop = $ten -ieq $exe -or ($ten -replace '_(x64|64x)\.exe$', '.exe') -ieq $exe
            Ghi "  Khớp '$exe'  : $(if ($khop) { 'CÓ' } else { 'không' })"
            if ($khop) { $found++ }
        }
        Ghi ""
    }
}
if ($exe) { Ghi "Tổng shortcut khớp '$exe': $found" }

try { $lines | Out-File $out -Encoding utf8; Write-Host "`nĐã ghi: $out" } catch { Write-Host "Không ghi được $out : $_" }
Read-Host "Nhấn Enter để đóng"
