# Chép các script bấm chạy (build\tien-ich) vào một thư mục đóng gói; mỗi .ps1 có kèm một .cmd để bấm đúp.
param([Parameter(Mandatory = $true)][string]$Out, [Parameter(Mandatory = $true)][string[]]$Names)
$ErrorActionPreference = 'Stop'
foreach ($n in $Names) {
    $src = Join-Path $PSScriptRoot 'tien-ich'
    if ($n -like '*.sh') {
        # bash refuses CRLF line ends
        [IO.File]::WriteAllText((Join-Path $Out $n), [IO.File]::ReadAllText((Join-Path $src $n)).Replace("`r`n", "`n"), (New-Object Text.UTF8Encoding($false)))
        continue
    }
    Copy-Item -LiteralPath (Join-Path $src "$n.ps1") -Destination $Out -Force
    # ASCII only: cmd.exe reads the file in the OEM code page.
    [IO.File]::WriteAllText((Join-Path $Out "$($n.ToUpperInvariant()).cmd"), "@echo off`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0$n.ps1`"`r`npause`r`n")
}
