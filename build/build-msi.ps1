<#
.SYNOPSIS
  Đóng gói bộ cài máy trạm: <Out>\SecureInstaller-goc.msi cùng Dong-goi.cmd (đưa server.json vào mà không cần WiX).
.DESCRIPTION
  Chạy build-portable.ps1 trước. Bộ cài gốc chứa một server.json trống nên chưa dùng được: phải qua Dong-goi.cmd.
.EXAMPLE
  ./build/build-portable.ps1 -Out D:\temp\si-client -Version 1.0
  ./build/build-msi.ps1 -Source D:\temp\si-client\SecureInstaller -Out D:\temp\si-msi -Version 1.0
#>
param(
    [Parameter(Mandatory = $true)][string]$Source,
    [Parameter(Mandatory = $true)][string]$Out,
    [string]$Version = '1.0'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$src = [IO.Path]::GetFullPath($Source); $outFull = [IO.Path]::GetFullPath($Out)
if (-not (Test-Path -LiteralPath (Join-Path $src 'SecureInstaller.exe'))) { throw "Không thấy SecureInstaller.exe trong $src. Hãy chạy build-portable.ps1 trước." }
# Windows Installer compares three numbers only.
$v = [version]$Version; $msiVersion = '{0}.{1}.{2}' -f $v.Major, $v.Minor, [Math]::Max(0, $v.Build)

$dotnet = @((Get-Command dotnet -All -ErrorAction SilentlyContinue).Source) + (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe') |
    Where-Object { $_ -and (Test-Path -LiteralPath $_) -and (& $_ --list-sdks 2>$null) } | Select-Object -First 1
if (-not $dotnet) { throw 'Không tìm thấy dotnet. Hãy cài .NET SDK 8.' }
$wixDir = Join-Path $repo 'samples\.cache\tools\wix-5.0.2'; $wix = Join-Path $wixDir 'wix.exe'
if (-not (Test-Path -LiteralPath $wix)) {
    & $dotnet tool install wix --version 5.0.2 --tool-path $wixDir
    if ($LASTEXITCODE -ne 0) { throw 'Không tải được WiX 5.0.2.' }
}
$env:DOTNET_ROOT = Split-Path -Parent $dotnet

$stage = Join-Path ([IO.Path]::GetTempPath()) ('SI_msi_' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage, (Join-Path $stage 'tools') | Out-Null
try {
    # Only the program: no vault, no logs, no data, and no Packager (that one belongs to the admin kit).
    foreach ($f in 'SecureInstaller.exe', 'D3DCompiler_47_cor3.dll', 'PenImc_cor3.dll', 'PresentationNative_cor3.dll', 'vcruntime140_cor3.dll', 'wpfgfx_cor3.dll', 'HUONG-DAN-SU-DUNG.txt', 'SecureInstaller.ThongBao.exe', 'SecureInstaller.ThongBao.exe.config') {
        Copy-Item -LiteralPath (Join-Path $src $f) -Destination $stage
    }
    Copy-Item -LiteralPath (Join-Path $src 'tools\BCU') -Destination (Join-Path $stage 'tools') -Recurse
    [IO.File]::WriteAllText((Join-Path $stage 'server.json'), '{}')
    New-Item -ItemType Directory -Force -Path $outFull | Out-Null
    & $wix build (Join-Path $PSScriptRoot 'may-tram.wxs') -arch x64 -d "Source=$stage" -d "Version=$msiVersion" -pdbtype none -o (Join-Path $outFull 'SecureInstaller-goc.msi')
    if ($LASTEXITCODE -ne 0) { throw "WiX thất bại (mã $LASTEXITCODE)." }
}
finally { Remove-Item -LiteralPath $stage -Recurse -Force }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'dong-goi-msi.ps1') -Destination (Join-Path $outFull 'Dong-goi.ps1') -Force
# ASCII only: cmd.exe reads the file in the OEM code page.
[IO.File]::WriteAllText((Join-Path $outFull 'Dong-goi.cmd'), "@echo off`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0Dong-goi.ps1`"`r`npause`r`n")
Write-Host "Xong: $outFull"
Write-Host 'Chép server.json của máy chủ vào thư mục này rồi bấm đúp Dong-goi.cmd để tạo SecureInstaller-may-tram.msi.'
