<#
.SYNOPSIS
  Đóng gói SecureInstaller Cập nhật (máy có Internet) thành thư mục chạy không cần cài.
.EXAMPLE
  ./build/build-capnhat.ps1 -Out D:\temp\capnhat
#>
param(
    [Parameter(Mandatory = $true)][string]$Out,
    [string]$Version = '1.0.0',
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
# A runtime-only dotnet (e.g. from installing .NET Desktop Runtime) may come first on PATH: pick one that has an SDK.
$dotnet = @((Get-Command dotnet -All -ErrorAction SilentlyContinue).Source) + (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe') |
    Where-Object { $_ -and (Test-Path -LiteralPath $_) -and (& $_ --list-sdks 2>$null) } | Select-Object -First 1
if (-not $dotnet) { $dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe' }
if (-not (Test-Path -LiteralPath $dotnet)) { throw 'Không tìm thấy dotnet. Hãy cài .NET SDK 8.' }

$dest = Join-Path ([System.IO.Path]::GetFullPath($Out)) 'SecureInstallerCapNhat'
# Publish into a fresh folder, then copy: publishing over an earlier build can drop the WPF native DLLs.
$stage = Join-Path ([IO.Path]::GetTempPath()) ('SI_capnhat_' + [guid]::NewGuid().ToString('N'))
try {
    & $dotnet publish (Join-Path $repo 'src\Installer.Updater\Installer.Updater.csproj') -c $Configuration -r win-x64 --self-contained `
        -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
        -p:Version=$Version -o $stage
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish thất bại (mã $LASTEXITCODE)" }
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    # theo-doi.json and tai-ve\ beside an earlier build are the user's data: only program files are replaced
    Copy-Item -Path (Join-Path $stage '*') -Destination $dest -Recurse -Force
}
finally { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host "Đã đóng gói vào $dest"
