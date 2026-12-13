<#
.SYNOPSIS
  Đưa kho thư mục (bản USB) lên máy chủ còn trống: push-server rồi push-data. Chạy trên máy quản trị qua DUA-KHO-LEN.cmd.
  Cần server.json của máy chủ nằm cạnh tệp này. Kho cũ chỉ được đọc.
#>
param([string]$Kho)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Kiem-tra-mang.ps1')
try {
    $json = Join-Path $PSScriptRoot 'server.json'
    if (-not (Test-Path -LiteralPath $json)) { throw 'Chưa có server.json. Chép C:\SecureInstallerServer\server.json của máy chủ vào thư mục này.' }
    $exe = Join-Path (Split-Path -Parent $PSScriptRoot) 'SecureInstaller\tools\SecureInstaller.Packager.exe'
    if (-not (Test-Path -LiteralPath $exe)) { throw "Không thấy $exe. Giữ thư mục SecureInstaller-BoQuanTri nằm cạnh thư mục SecureInstaller." }
    if (-not $Kho) { $Kho = (Read-Host 'Thư mục kho cũ (có thư mục vault bên trong)').Trim().Trim('"') }
    if (-not (Test-Path -LiteralPath (Join-Path $Kho 'vault\vault.meta'))) { throw "$Kho không phải thư mục kho (không thấy vault\vault.meta)." }

    $cfg = Read-ServerJson $json
    $address = $cfg.addresses | Where-Object { Test-Address $_ $cfg.port $cfg.pin_sha256_b64 } | Select-Object -First 1
    if (-not $address) { throw 'Chưa nối được tới máy chủ nên chưa đưa gì lên. Xem các dòng [LỖI] ở trên.' }

    Write-Host ''
    $user = Read-Host 'Tài khoản quản trị của kho cũ [admin]'; if (-not $user) { $user = 'admin' }
    $serverUser = Read-Host 'Tài khoản quản trị của máy chủ [admin]'; if (-not $serverUser) { $serverUser = 'admin' }
    $common = @($Kho, '--server', $address, '--port', $cfg.port, '--pin', $cfg.pin_sha256_b64, '--user', $user, '--server-user', $serverUser)

    Write-Host ''; Write-Host '1/2. Phần mềm và tài khoản (hỏi mật khẩu kho cũ, rồi mật khẩu máy chủ)' -ForegroundColor Cyan
    $csv = Join-Path $PSScriptRoot ('mat-khau-tam-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.csv')
    & $exe push-server @common --out-passwords $csv
    $pushed = -not $LASTEXITCODE
    if (-not $pushed -and (Read-Host 'Bước 1 chưa xong. Kho đã lên máy chủ từ lần trước và chỉ còn bước 2? (C/K)') -notmatch '^[cC]') { throw 'Dừng ở bước 1. Xem dòng báo lỗi ở trên.' }

    Write-Host ''; Write-Host '2/2. Dữ liệu tổng, sổ sửa chữa, nhật ký (hỏi lại hai mật khẩu)' -ForegroundColor Cyan
    & $exe push-data @common
    while ($LASTEXITCODE) {
        Write-Note 'Chỉ chạy tiếp khi vừa bị ngắt giữa chừng và chưa ai dùng máy chủ: lệnh gửi lại toàn bộ dữ liệu của kho cũ.'
        if ((Read-Host 'Chạy tiếp phần còn lại? (C/K)') -notmatch '^[cC]') { throw 'Dừng ở bước 2. Xem dòng báo lỗi ở trên.' }
        & $exe push-data @common --continue
    }
    Write-Host ''; Write-Host 'XONG.' -ForegroundColor Green
    if (Test-Path -LiteralPath $csv) { Write-Host "Mật khẩu tạm của các tài khoản: $csv (phát xong thì xóa)" }
    Write-Host 'Việc tiếp theo: trên máy chủ chạy MAY-CHU.cmd › 3 để tạo server.json cho máy trạm.'
}
catch { Write-Host "LỖI: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
