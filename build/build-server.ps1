<#
.SYNOPSIS
  Đóng gói SecureInstaller Server (win-x64, tự chứa) cùng install-server.ps1.
.EXAMPLE
  ./build/build-server.ps1 -Out D:\temp\si-server
#>
param(
    [Parameter(Mandatory = $true)][string]$Out,
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
# A runtime-only dotnet (e.g. from installing .NET Desktop Runtime) may come first on PATH: pick one that has an SDK.
$dotnet = @((Get-Command dotnet -All -ErrorAction SilentlyContinue).Source) + (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe') |
    Where-Object { $_ -and (Test-Path -LiteralPath $_) -and (& $_ --list-sdks 2>$null) } | Select-Object -First 1
if (-not $dotnet) { $dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe' }
if (-not (Test-Path -LiteralPath $dotnet)) { throw 'Không tìm thấy dotnet. Hãy cài .NET SDK 8.' }

$outFull = [System.IO.Path]::GetFullPath($Out)
Write-Host "Đang đóng gói máy chủ vào $outFull ..."
& $dotnet publish (Join-Path $repo 'src\Installer.Server') -c $Configuration -r win-x64 --self-contained -o $outFull
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish thất bại.' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'install-server.ps1') -Destination $outFull -Force
& (Join-Path $PSScriptRoot 'chep-tien-ich.ps1') -Out $outFull -Names 'May-chu', 'Kiem-tra-mang', 'CAI-PROXY.sh'
Write-Host "Xong. Chép thư mục này sang máy chủ rồi bấm đúp MAY-CHU.cmd."
