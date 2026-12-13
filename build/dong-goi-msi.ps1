<#
.SYNOPSIS
  Đưa server.json nằm cạnh tệp này vào bộ cài máy trạm: SecureInstaller-goc.msi -> SecureInstaller-may-tram.msi.
  Chỉ dùng công cụ có sẵn của Windows; không cần quyền quản trị, không cần mạng.
#>
param([string]$Dir = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
$goc = Join-Path $Dir 'SecureInstaller-goc.msi'; $json = Join-Path $Dir 'server.json'; $out = Join-Path $Dir 'SecureInstaller-may-tram.msi'
$work = Join-Path ([IO.Path]::GetTempPath()) ('SI_goi_' + [guid]::NewGuid().ToString('N'))
try {
    if (-not (Test-Path -LiteralPath $goc)) { throw 'Thiếu SecureInstaller-goc.msi trong thư mục này.' }
    if (-not (Test-Path -LiteralPath $json)) { throw 'Chưa có server.json. Hãy chép tệp server.json của máy chủ vào thư mục này.' }
    $cfg = $null
    try {
        $cfg = [IO.File]::ReadAllText($json) | ConvertFrom-Json
        if ($cfg.json) { $cfg = ($cfg.json | ConvertFrom-Json).config }   # the signed form, as an installed PC keeps it
    } catch { }
    if (-not ($cfg -and $cfg.addresses -and $cfg.pin_sha256_b64)) { throw 'server.json bị hỏng hoặc không phải của SecureInstaller.' }
    if (-not ($cfg.vault_id -and $cfg.signing_public_key_b64) -or $cfg.vault_id -eq [guid]::Empty) {
        throw 'server.json chưa đủ thông tin. Trên máy chủ, hãy chạy lệnh client-config rồi chép lại.'
    }

    New-Item -ItemType Directory -Path $work | Out-Null
    Copy-Item -LiteralPath $json -Destination (Join-Path $work 'server.json')
    $msi = Join-Path $work 'a.msi'; Copy-Item -LiteralPath $goc -Destination $msi
    Push-Location -LiteralPath $work
    try { & "$env:SystemRoot\System32\makecab.exe" server.json server.cab | Out-Null; $code = $LASTEXITCODE } finally { Pop-Location }
    if ($code) { throw "makecab báo lỗi $code." }

    $file = Join-Path $work 'server.json'
    $wi = New-Object -ComObject WindowsInstaller.Installer; $db = $wi.OpenDatabase($msi, 1)
    function Invoke-Sql([string]$sql, $rec) { $view = $db.OpenView($sql); if ($rec) { $view.Execute($rec) } else { $view.Execute() }; $view.Close() }
    $rec = $wi.CreateRecord(1); $rec.SetStream(1, (Join-Path $work 'server.cab'))
    Invoke-Sql "UPDATE ``_Streams`` SET ``Data``=? WHERE ``Name``='server.cab'" $rec
    Invoke-Sql "UPDATE ``File`` SET ``FileSize``=$((Get-Item -LiteralPath $file).Length) WHERE ``File``='server.json'"
    $h = $wi.FileHash($file, 0)
    Invoke-Sql "UPDATE ``MsiFileHash`` SET ``HashPart1``=$($h.IntegerData(1)), ``HashPart2``=$($h.IntegerData(2)), ``HashPart3``=$($h.IntegerData(3)), ``HashPart4``=$($h.IntegerData(4)) WHERE ``File_``='server.json'"
    # Another product and package code: the same ones with other contents are refused on a PC that has the earlier file (1638).
    Invoke-Sql "UPDATE ``Property`` SET ``Value``='{$([guid]::NewGuid().ToString().ToUpper())}' WHERE ``Property``='ProductCode'"
    $sum = $db.SummaryInformation(3); $sum.Property(9) = "{$([guid]::NewGuid().ToString().ToUpper())}"; $sum.Persist(); $db.Commit()
    foreach ($o in $sum, $h, $rec, $db, $wi) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($o) }
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    Move-Item -LiteralPath $msi -Destination $out -Force
    Write-Host "Xong: $out"
    Write-Host "Máy chủ: $($cfg.addresses -join ', ')"
}
catch { Write-Host "LỖI: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
finally { if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force } }
