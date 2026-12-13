<#
.SYNOPSIS
  Cài SecureInstaller Server thành dịch vụ Windows (chạy bằng quyền quản trị, ngay trong thư mục đã chép sang máy chủ).
  Chạy lại được: dừng dịch vụ, cập nhật rồi chạy lại; không bao giờ xóa DataDir.
.EXAMPLE
  ./install-server.ps1 -DataDir D:\SecureInstallerData -Port 8443 -Admin admin -Address may-chu.local
#>
param(
    [string]$DataDir = 'D:\SecureInstallerData',
    [int]$Port = 8443,
    [string]$Admin = 'admin',
    # Nhiều địa chỉ (tên miền, IP) cách nhau dấu phẩy: máy trạm thử từ trái sang.
    [ValidatePattern('^[\w.\-]+(\s*,\s*[\w.\-]+)*$')] [string]$Address = $env:COMPUTERNAME,
    # Tạo chứng chỉ mới (mặc định giữ chứng chỉ đang dùng; máy khách phải nhận lại mã ghim mới).
    [switch]$NewCert
)

$ErrorActionPreference = 'Stop'
$svcName = 'SecureInstallerServer'

$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Cần chạy script này bằng quyền quản trị (Run as administrator).' -ForegroundColor Red
    exit 1
}

$addresses = @($Address -split '\s*,\s*')
$dir = $PSScriptRoot
$exe = Join-Path $dir 'Installer.Server.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Không thấy Installer.Server.exe trong $dir." }
$settingsPath = Join-Path $dir 'appsettings.json'
$serverJson = Join-Path $dir 'server.json'

$svc = Get-Service -Name $svcName -ErrorAction SilentlyContinue
if ($svc) {
    Write-Host 'Dịch vụ đã có: dừng để cập nhật...'
    Stop-Service -Name $svcName -Force
    $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
}

# 1. Thư mục dữ liệu: chỉ SYSTEM và Administrators.
New-Item -ItemType Directory -Force -Path $DataDir | Out-Null
& icacls $DataDir /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Không đặt được quyền cho thư mục dữ liệu.' }

# 2-3. Chứng chỉ tự ký và appsettings.json (giữ cái cũ nếu có, trừ khi -NewCert).
$existing = $null
if ((Test-Path -LiteralPath $settingsPath) -and -not $NewCert) {
    $existing = (Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json).SecureInstaller
}
$thumb = if ($existing) { $existing.CertThumbprint } else { $null }
if ($thumb -and -not (Test-Path "Cert:\LocalMachine\My\$thumb")) { $thumb = $null }
if (-not $thumb) {
    $cert = New-SelfSignedCertificate -DnsName $addresses -CertStoreLocation Cert:\LocalMachine\My `
        -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(10)
    $thumb = $cert.Thumbprint
}
$settings = @{ SecureInstaller = @{ DataDir = $DataDir; Port = $Port; CertThumbprint = $thumb; MaxConcurrentDownloads = 20; DevHttp = $false } }
[IO.File]::WriteAllText($settingsPath, ($settings | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding($false)))

# 4. Quản trị viên đầu tiên (chỉ khi chưa có cơ sở dữ liệu).
if (-not (Get-ChildItem -LiteralPath $DataDir -Filter '*.db' -Recurse -ErrorAction SilentlyContinue)) {
    $s1 = Read-Host -AsSecureString "Mật khẩu cho quản trị viên '$Admin'"
    $s2 = Read-Host -AsSecureString 'Nhập lại mật khẩu'
    $b1 = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s1)
    $b2 = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s2)
    try {
        $p1 = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b1)
        $p2 = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b2)
        if ($p1 -ne $p2 -or [string]::IsNullOrEmpty($p1)) { throw 'Mật khẩu trống hoặc hai lần nhập không khớp.' }
        $oldEnc = $OutputEncoding
        $OutputEncoding = New-Object System.Text.UTF8Encoding($false) # PS 5.1 pipes ASCII by default: Vietnamese characters would become '?'
        try { "$p1`r`n$p2" | & $exe setup --data $DataDir --admin $Admin }
        finally { $OutputEncoding = $oldEnc }
        if ($LASTEXITCODE -ne 0) { throw 'Tạo tài khoản quản trị thất bại.' }
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b1)
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b2)
    }
}

# 5. Dịch vụ.
if (-not $svc) {
    New-Service -Name $svcName -BinaryPathName "`"$exe`"" -DisplayName 'SecureInstaller Server' `
        -StartupType Automatic | Out-Null
}
Start-Service -Name $svcName

# 6. Tường lửa.
$rule = 'SecureInstaller Server'
Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName $rule -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow | Out-Null

# 7. Mã ghim (SHA-256 của SPKI, Base64) do chính Installer.Server.exe tính để khớp tuyệt đối với máy khách.
$pinOut = & $exe pin --thumbprint $thumb
if ($LASTEXITCODE -ne 0 -or -not $pinOut) { throw 'Không tính được mã ghim chứng chỉ.' }
$pin = ([string]($pinOut | Select-Object -First 1)).Trim()
Write-Host "Mã ghim chứng chỉ: $pin"

# 8. server.json cho máy khách (VaultId và khóa công khai được điền sau lần đẩy kho đầu tiên).
$cfg = [ordered]@{ addresses = $addresses; port = $Port; pin_sha256_b64 = $pin; vault_id = [guid]::Empty.ToString(); signing_public_key_b64 = '' }
[IO.File]::WriteAllText($serverJson, ($cfg | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))
Write-Host "Đã ghi $serverJson. Sau khi đẩy kho lên, chạy: Installer.Server.exe client-config --out `"$serverJson`""
Write-Host 'Xong.'
