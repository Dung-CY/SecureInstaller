<#
.SYNOPSIS
  Bảng chọn cho máy chủ SecureInstaller: cài hoặc cập nhật, kiểm tra, tạo server.json, sao lưu. Chạy qua MAY-CHU.cmd.
#>
param([ValidateSet('', 'cai', 'kiem-tra', 'server-json', 'sao-luu')][string]$Viec = '')
$ErrorActionPreference = 'Stop'
$svcName = 'SecureInstallerServer'

$me = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    exit
}
. (Join-Path $PSScriptRoot 'Kiem-tra-mang.ps1')

function Read-Value([string]$ask, [string]$default) { $v = Read-Host "$ask [$default]"; if ($v.Trim()) { $v.Trim() } else { $default } }
# The installed server: its folder and what it runs with; null before the first install.
function Get-Server {
    $s = Get-CimInstance Win32_Service -Filter "Name='$svcName'"
    if (-not $s) { return $null }
    $dir = Split-Path -Parent $s.PathName.Trim('"')
    $set = ([IO.File]::ReadAllText((Join-Path $dir 'appsettings.json')) | ConvertFrom-Json).SecureInstaller
    [pscustomobject]@{ Dir = $dir; State = $s.State; DataDir = $set.DataDir; Port = [int]$set.Port; Thumb = $set.CertThumbprint; Json = (Join-Path $dir 'server.json') }
}
function Get-Installed { $s = Get-Server; if (-not $s) { throw 'Máy này chưa cài máy chủ. Chọn mục 1 trước.' }; $s }
function Invoke-Install([string]$dir, [string]$data, [int]$port, [string]$admin, [string]$address) {
    # its own process (install-server.ps1 ends with exit on some errors), on this console: it asks for the password
    $p = Start-Process powershell.exe -NoNewWindow -Wait -PassThru -ArgumentList ("-NoProfile -ExecutionPolicy Bypass -File `"$dir\install-server.ps1`" " +
        "-DataDir `"$($data.TrimEnd('\'))`" -Port $port -Admin `"$admin`" -Address `"$address`"")
    if ($p.ExitCode) { throw 'Cài máy chủ chưa xong. Xem dòng báo lỗi ở trên.' }
}
function Copy-Program([string]$to) {
    # The two settings files belong to the installed server: the ones of a new package have no certificate and no data folder.
    & robocopy.exe $PSScriptRoot $to /E /XF appsettings.json server.json /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Không chép được chương trình vào $to (robocopy $LASTEXITCODE)." }
}
function Write-ClientJson($s) {
    & (Join-Path $s.Dir 'Installer.Server.exe') client-config --out $s.Json | Out-Host
    if ($LASTEXITCODE) { Write-Note 'Chưa tạo được server.json đầy đủ: đưa kho lên trước (DUA-KHO-LEN.cmd trên máy quản trị), rồi chọn lại mục 3.'; return }
    Write-Ok "server.json cho máy trạm: $($s.Json)"
}

function Install-Server {
    $s = Get-Server
    if ($s) {
        $same = [IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\') -eq [IO.Path]::GetFullPath($s.Dir).TrimEnd('\')
        if ($same) { throw "Đây là thư mục máy chủ đang chạy. Muốn cập nhật: chép thư mục của bản mới vào chỗ khác rồi chạy MAY-CHU.cmd trong thư mục mới." }
        $cfg = Read-ServerJson $s.Json
        $new = (Get-Item (Join-Path $PSScriptRoot 'Installer.Server.exe')).LastWriteTime; $old = (Get-Item (Join-Path $s.Dir 'Installer.Server.exe')).LastWriteTime
        Write-Host "Cập nhật máy chủ ở $($s.Dir). Bản đang chạy: $($old.ToString('dd/MM/yyyy HH:mm')); bản mới: $($new.ToString('dd/MM/yyyy HH:mm'))."
        if ($new -lt $old) { Write-Note 'Bản trong thư mục này CŨ HƠN bản đang chạy.' }
        Write-Host 'Dữ liệu, chứng chỉ và địa chỉ được giữ nguyên. Nên sao lưu trước (mục 4).'
        if ((Read-Host 'Cập nhật bây giờ? (C/K)') -notmatch '^[cC]') { return }
        Stop-Service $svcName -Force; (Get-Service $svcName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
        try { Copy-Program $s.Dir } catch { Start-Service $svcName; throw }
        Invoke-Install $s.Dir $s.DataDir $s.Port 'admin' ($cfg.addresses -join ',')
        if ((Read-ServerJson $s.Json).pin_sha256_b64 -cne $cfg.pin_sha256_b64) { Write-Bad 'Chứng chỉ đã đổi, máy trạm cũ sẽ không nối được.' 'phát lại server.json cho máy trạm (hướng dẫn mục 7.2).' }
        Write-ClientJson (Get-Server)
    }
    else {
        $ip = (Get-NetIPConfiguration | Where-Object { $_.IPv4DefaultGateway -and $_.NetAdapter.Status -eq 'Up' } | Select-Object -First 1).IPv4Address.IPAddress
        $drive = if (Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='D:' AND DriveType=3") { 'D:' } else { 'C:' }
        Write-Host 'Cài máy chủ mới. Nhấn Enter để lấy giá trị trong ngoặc vuông.'
        Write-Host 'Địa chỉ: IP hoặc tên miền máy trạm sẽ gọi. Có nhiều thì cách nhau dấu phẩy, máy trạm thử từ trái sang.'
        $address = Read-Value 'Địa chỉ máy chủ' "$ip"
        $port = [int](Read-Value 'Cổng' '8443')
        $data = Read-Value 'Thư mục dữ liệu' "$drive\SecureInstallerData"
        $admin = Read-Value 'Tên tài khoản quản trị' 'admin'
        $dir = 'C:\SecureInstallerServer'
        if ([IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\') -ne $dir) { Copy-Program $dir }
        Write-Host 'Mật khẩu quản trị KHÔNG lấy lại được: hãy ghi lại và cất nơi an toàn.' -ForegroundColor Yellow
        Invoke-Install $dir $data $port $admin $address
        Write-Host "Việc tiếp theo: chép $dir\server.json vào SecureInstaller-BoQuanTri trên máy quản trị rồi chạy DUA-KHO-LEN.cmd ở đó." -ForegroundColor Cyan
    }
    Test-Server
}

function Test-Server {
    $s = Get-Installed
    Write-Host ''; Write-Host "Máy chủ ở $($s.Dir), dữ liệu ở $($s.DataDir)" -ForegroundColor Cyan
    if ($s.State -eq 'Running') { Write-Ok 'Dịch vụ đang chạy.' } else { Write-Bad "Dịch vụ đang dừng ($($s.State))." "chạy Start-Service $svcName; vẫn dừng thì xem Event Viewer › Windows Logs › Application." }
    $listen = Get-NetTCPConnection -State Listen -LocalPort $s.Port -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $listen) { Write-Bad "Không có chương trình nào nghe ở cổng $($s.Port)." 'khởi động lại dịch vụ.' }
    elseif ((Get-Process -Id $listen.OwningProcess).Name -ne 'Installer.Server') { Write-Bad "Cổng $($s.Port) đang bị $((Get-Process -Id $listen.OwningProcess).Name) chiếm." 'tắt chương trình đó hoặc đổi cổng.' }
    else { Write-Ok "Đang nghe ở cổng $($s.Port)." }
    if (Get-NetFirewallRule -DisplayName 'SecureInstaller Server' -ErrorAction SilentlyContinue | Where-Object { $_.Enabled -eq 'True' -and $_.Action -eq 'Allow' }) { Write-Ok 'Tường lửa Windows đã mở cổng.' }
    else { Write-Bad 'Tường lửa Windows chưa mở cổng.' 'chạy lại install-server.ps1.' }
    $cert = Get-Item "Cert:\LocalMachine\My\$($s.Thumb)" -ErrorAction SilentlyContinue
    if (-not $cert) { Write-Bad 'Không thấy chứng chỉ của máy chủ.' 'xem hướng dẫn mục 7.2.' }
    elseif ($cert.NotAfter -lt (Get-Date).AddDays(60)) { Write-Note "Chứng chỉ hết hạn ngày $($cert.NotAfter.ToString('dd/MM/yyyy'))." }
    else { Write-Ok "Chứng chỉ còn hạn tới $($cert.NotAfter.ToString('dd/MM/yyyy'))." }
    $free = (Get-PSDrive ([IO.Path]::GetPathRoot($s.DataDir)[0])).Free / 1GB
    if ($free -lt 10) { Write-Note ('Ổ dữ liệu chỉ còn {0:0.#} GB trống.' -f $free) } else { Write-Ok ('Ổ dữ liệu còn {0:0} GB trống.' -f $free) }
    $cfg = Read-ServerJson $s.Json
    if ($cfg.vault_id -eq [guid]::Empty -or -not $cfg.signing_public_key_b64) { Write-Note 'server.json chưa đủ cho máy trạm: đưa kho lên rồi chọn mục 3.' } else { Write-Ok 'server.json đã đủ cho máy trạm.' }
    foreach ($a in $cfg.addresses) { [void](Test-Address $a $cfg.port $cfg.pin_sha256_b64) }
}

function Backup-Server {
    $s = Get-Installed
    $root = Read-Host 'Thư mục chứa bản sao lưu (nên là ổ khác hoặc ổ USB, ví dụ F:\SaoLuu)'
    if (-not $root.Trim()) { return }
    $to = Join-Path $root.Trim() ('SecureInstaller-' + (Get-Date -Format 'yyyy-MM-dd-HHmm'))
    if ([IO.Path]::GetFullPath($to).StartsWith($s.DataDir.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Không sao lưu vào trong chính thư mục dữ liệu.' }
    New-Item -ItemType Directory -Path $to | Out-Null
    & icacls.exe $to /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
    if ($LASTEXITCODE) { Write-Note 'Ổ này không đặt được quyền riêng cho bản sao lưu: hãy cất nơi chỉ quản trị đọc được.' }
    Write-Host 'Dừng dịch vụ để sao lưu. Máy trạm tạm chờ mạng cho tới khi xong.'
    $running = $s.State -eq 'Running'
    Stop-Service $svcName -Force
    try {
        & robocopy.exe $s.DataDir (Join-Path $to 'du-lieu') /E /NFL /NDL /NJH /NP | Out-Host
        if ($LASTEXITCODE -ge 8) { throw "Sao lưu CHƯA đủ (robocopy $LASTEXITCODE). Đừng dùng bản ở $to." }
        Copy-Item -LiteralPath (Join-Path $s.Dir 'appsettings.json'), $s.Json -Destination $to
    }
    finally { if ($running) { Start-Service $svcName } }
    Write-Ok "Đã sao lưu vào $to"
    Write-Note 'Chứng chỉ không nằm trong bản này. Muốn giữ cả chứng chỉ, chụp snapshot máy ảo. Khôi phục: hướng dẫn mục 8.2.'
}

$jobs = @{ 'cai' = { Install-Server }; 'kiem-tra' = { Test-Server }; 'server-json' = { Write-ClientJson (Get-Installed) }; 'sao-luu' = { Backup-Server } }
if ($Viec) { try { & $jobs[$Viec]; exit 0 } catch { Write-Host "LỖI: $($_.Exception.Message)" -ForegroundColor Red; exit 1 } }
$keys = @{ '1' = 'cai'; '2' = 'kiem-tra'; '3' = 'server-json'; '4' = 'sao-luu' }
while ($true) {
    Write-Host ''; Write-Host 'MÁY CHỦ SECUREINSTALLER' -ForegroundColor Cyan
    Write-Host '  1. Cài máy chủ, hoặc cập nhật lên bản trong thư mục này'
    Write-Host '  2. Kiểm tra máy chủ và đường mạng'
    Write-Host '  3. Tạo server.json cho máy trạm (sau khi đã đưa kho lên)'
    Write-Host '  4. Sao lưu'
    Write-Host '  0. Thoát'
    $k = (Read-Host 'Chọn').Trim()
    if ($k -eq '0') { exit }
    if ($keys[$k]) { try { & $jobs[$keys[$k]] } catch { Write-Host "LỖI: $($_.Exception.Message)" -ForegroundColor Red } }
}
