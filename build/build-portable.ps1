<#
.SYNOPSIS
  Đóng gói SecureInstaller thành thư mục portable (chép được vào USB).
.EXAMPLE
  ./build/build-portable.ps1 -Out D:\temp\usb -InitVault -Admin admin -WithDemo
#>
param(
    [Parameter(Mandatory = $true)][string]$Out,
    [switch]$InitVault,
    [string]$Admin = 'admin',
    [switch]$WithDemo,
    # Bộ phần mềm demo: 'test' (đủ loại bộ cài để kiểm thử) hoặc 'office' (Chrome, Edge, LibreOffice, UniKey, 7-Zip).
    [ValidateSet('test', 'office')][string]$DemoSet = 'test',
    [string]$Configuration = 'Release',
    # Phiên bản gắn vào SecureInstaller.exe và Packager (máy khách so sánh để tự cập nhật).
    [string]$Version = '1.0',
    # Chỉ dùng cho CI/thử nghiệm: mật khẩu truyền qua tham số sẽ hiện trong danh sách tiến trình.
    [string]$AdminPassword,
    # Thư mục chứa bộ cài demo đã tải (tải về đây nếu thiếu).
    [string]$DemoCache
)

$ErrorActionPreference = 'Stop'

if ($WithDemo -and -not $InitVault) { throw 'Tùy chọn -WithDemo cần đi kèm -InitVault.' }

$repo = Split-Path -Parent $PSScriptRoot
if (-not $DemoCache) { $DemoCache = Join-Path $repo 'samples\.cache\installers' }
# A runtime-only dotnet (e.g. from installing .NET Desktop Runtime) may come first on PATH: pick one that has an SDK.
$dotnet = @((Get-Command dotnet -All -ErrorAction SilentlyContinue).Source) + (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe') |
    Where-Object { $_ -and (Test-Path -LiteralPath $_) -and (& $_ --list-sdks 2>$null) } | Select-Object -First 1
if (-not $dotnet) { $dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe' }
if (-not (Test-Path -LiteralPath $dotnet)) { throw 'Không tìm thấy dotnet. Hãy cài .NET SDK 8.' }

$outFull = [System.IO.Path]::GetFullPath($Out)
$appDir = Join-Path $outFull 'SecureInstaller'
$toolsDir = Join-Path $appDir 'tools'
$vaultDir = Join-Path $appDir 'vault'

if ($InitVault -and (Test-Path -LiteralPath $vaultDir)) {
    throw "Kho đã tồn tại tại $vaultDir. Script không bao giờ ghi đè kho; hãy xóa thủ công hoặc bỏ -InitVault."
}

# Lấy mật khẩu trước khi build để người dùng không phải chờ rồi mới bị hỏi.
$plain = $null
if ($InitVault) {
    if ($AdminPassword) { $plain = $AdminPassword }
    else {
        $s1 = Read-Host -AsSecureString "Mật khẩu cho quản trị viên '$Admin'"
        $s2 = Read-Host -AsSecureString 'Nhập lại mật khẩu'
        $b1 = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s1)
        $b2 = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s2)
        try {
            $p1 = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b1)
            $p2 = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($b2)
            if ($p1 -ne $p2) { throw 'Hai mật khẩu không khớp.' }
            if ([string]::IsNullOrEmpty($p1)) { throw 'Mật khẩu không được để trống.' }
            $plain = $p1
        }
        finally {
            [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b1)
            [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($b2)
            $p1 = $null; $p2 = $null
        }
    }
}

# Windows PowerShell 5.1 mangles '"' when passing arguments to a native exe, so the vault would get a different password.
if ($plain -and $plain.Contains('"')) { $plain = $null; throw 'Mật khẩu không được chứa dấu ngoặc kép (")' }

function Publish-Project([string]$proj, [string]$dest) {
    # Publish into a fresh folder, then copy: publishing straight into a folder that already holds an earlier build
    # deletes the WPF native DLLs (*_cor3.dll) on every second run, and the app then cannot start.
    $stage = Join-Path ([IO.Path]::GetTempPath()) ('SI_publish_' + [guid]::NewGuid().ToString('N'))
    & $dotnet publish (Join-Path $repo $proj) -c $Configuration -r win-x64 --self-contained `
        -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:Version=$Version -o $stage
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish thất bại cho $proj (mã $LASTEXITCODE)" }
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item -Path (Join-Path $stage '*') -Destination $dest -Recurse -Force
    Remove-Item -LiteralPath $stage -Recurse -Force
}

Publish-Project 'src\Installer.App' $appDir
Publish-Project 'src\Installer.Packager' $toolsDir

# The corner-box notifier (.NET Framework 4.6.2, starts at once): only the exe and its config go beside SecureInstaller.exe.
$notifierOut = Join-Path ([IO.Path]::GetTempPath()) ('SI_notifier_' + [guid]::NewGuid().ToString('N'))
& $dotnet build (Join-Path $repo 'src\Installer.Notifier') -c Release -p:Version=$Version -o $notifierOut
if ($LASTEXITCODE -ne 0) { throw "dotnet build thất bại cho Installer.Notifier (mã $LASTEXITCODE)" }
foreach ($n in 'SecureInstaller.ThongBao.exe', 'SecureInstaller.ThongBao.exe.config') {
    if (-not (Test-Path -LiteralPath (Join-Path $notifierOut $n))) { throw "Thiếu $n sau khi build Installer.Notifier." }
    Copy-Item -LiteralPath (Join-Path $notifierOut $n) -Destination $appDir -Force
}
Remove-Item -LiteralPath $notifierOut -Recurse -Force

# User guide ships next to the exe in every build.
Copy-Item (Join-Path $repo 'docs\HUONG-DAN-SU-DUNG.txt') (Join-Path $appDir 'HUONG-DAN-SU-DUNG.txt') -Force
# Only an admin uses these, so they go in their own folder beside the program: the import templates (Dữ liệu tổng, Đơn vị)
# and the sample scripts for the package editor. Copies that an earlier build put beside the exe are removed, by name only.
$adminDir = Join-Path $outFull 'SecureInstaller-BoQuanTri'
$scriptDir = Join-Path $adminDir 'Script-mau'
New-Item -ItemType Directory -Force -Path $scriptDir | Out-Null
$oldScriptDir = Join-Path $appDir 'Script-mau'
foreach ($f in Get-ChildItem (Join-Path $repo 'samples') -Filter 'mau-*.xlsx') {
    Copy-Item -LiteralPath $f.FullName -Destination $adminDir -Force
    Remove-Item -LiteralPath (Join-Path $appDir $f.Name) -Force -ErrorAction SilentlyContinue
}
foreach ($f in Get-ChildItem (Join-Path $repo 'samples\Script-mau') -File) {
    Copy-Item -LiteralPath $f.FullName -Destination $scriptDir -Force
    Remove-Item -LiteralPath (Join-Path $oldScriptDir $f.Name) -Force -ErrorAction SilentlyContinue
}
if ((Test-Path -LiteralPath $oldScriptDir) -and -not (Get-ChildItem -LiteralPath $oldScriptDir -Force)) { Remove-Item -LiteralPath $oldScriptDir -Force }

& (Join-Path $PSScriptRoot 'chep-tien-ich.ps1') -Out $adminDir -Names 'Dua-kho-len', 'Kiem-tra-mang'

$packager = Join-Path $toolsDir 'SecureInstaller.Packager.exe'
if (-not (Test-Path -LiteralPath $packager)) { throw "Không thấy $packager sau khi publish." }
foreach ($dll in 'D3DCompiler_47_cor3.dll', 'PenImc_cor3.dll', 'PresentationNative_cor3.dll', 'vcruntime140_cor3.dll', 'wpfgfx_cor3.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $appDir $dll))) { throw "Thiếu $dll cạnh SecureInstaller.exe sau khi publish (app sẽ không mở được)." }
}

# Bulk Crap Uninstaller (Apache 2.0, portable, self-contained) removes installed apps and their leftovers:
# tools\BCU\BCU-console.exe. Pinned to the release's SHA-256; cached in samples\.cache\tools; only unpacked, never run here.
$bcuVer = '6.3'; $bcuFile = 'BCUninstaller_6.3.0_portable.7z'
$bcuSha = '1ab75c8fdb88cfc8c05012ef21136f35e7c477bb58b7f69d7d3b4495179c5dc3'
$bcuDir = Join-Path $toolsDir 'BCU'
if (-not (Test-Path -LiteralPath (Join-Path $bcuDir 'BCU-console.exe'))) {
    $cache = Join-Path $repo 'samples\.cache\tools'
    New-Item -ItemType Directory -Force -Path $cache | Out-Null
    $archive = Join-Path $cache $bcuFile
    if (-not (Test-Path -LiteralPath $archive)) {
        Write-Host "Tải Bulk Crap Uninstaller $bcuVer..."
        Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/releases/download/v$bcuVer/$bcuFile" -OutFile $archive
    }
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash -ne $bcuSha) {
        Remove-Item -LiteralPath $archive -Force
        throw "Sai mã SHA-256 của $bcuFile (đã xóa bản tải về, chạy lại để tải lại)."
    }
    $tmp = Join-Path $cache 'bcu-x'
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    & "$env:SystemRoot\System32\tar.exe" -xf $archive -C $tmp win-x64 Licence.txt NOTICE
    if ($LASTEXITCODE -ne 0) { throw "Không giải nén được $bcuFile (cần Windows có tar.exe hỗ trợ 7z)." }
    if (Test-Path -LiteralPath $bcuDir) { Remove-Item -LiteralPath $bcuDir -Recurse -Force }
    Move-Item -LiteralPath (Join-Path $tmp 'win-x64') -Destination $bcuDir
    Copy-Item (Join-Path $tmp 'Licence.txt'), (Join-Path $tmp 'NOTICE') -Destination $bcuDir -Force
    Remove-Item -LiteralPath $tmp -Recurse -Force
}

function Get-MsiProductCode([string]$msi) {
    # Chỉ đọc bảng Property của MSI, không chạy bộ cài.
    $wi = New-Object -ComObject WindowsInstaller.Installer
    $db = $wi.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $wi, @($msi, 0))
    $view = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, @("SELECT Value FROM Property WHERE Property='ProductCode'"))
    $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null) | Out-Null
    $rec = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    $rec.GetType().InvokeMember('StringData', 'GetProperty', $null, $rec, @(1))
}

function Add-DemoInstaller($i, [string]$file) {
    $kind = [string]$i.kind
    # InstallerKind has no "Exe": a plain exe with no specific installer tech is Unknown (its UninstallString runs as is).
    $ik = $kind.ToLowerInvariant(); if ($ik -eq 'exe') { $ik = 'unknown' }
    $m = [ordered]@{
        id = $i.id; name = $i.name; version = $i.version; installer_file = $i.file
        installer_kind = $ik; detect = @{ display_name_regex = $i.display_regex }
    }
    if ($kind -eq 'Msi') { $m.installer_type = 'msi'; $m.detect.product_code = Get-MsiProductCode $file }
    elseif ($kind -eq 'Zip') { $m.installer_type = 'zip'; $m.target_dir = $i.target_dir }
    else {
        $m.installer_type = 'exe'
        # An explicit silent_args in the list wins (e.g. RustDesk needs --silent-install); otherwise by kind.
        if ($i.PSObject.Properties.Name -contains 'silent_args' -and $i.silent_args) { $m.silent_args = $i.silent_args }
        else { $m.silent_args = switch ($kind) { 'Inno' { '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' } 'Nsis' { '/S' } 'Burn' { '/quiet /norestart' } } }
    }
    $t = Join-Path ([System.IO.Path]::GetTempPath()) ('SI_demo_' + [guid]::NewGuid().ToString('N'))
    try {
        New-Item -ItemType Directory -Path (Join-Path $t 'installer') | Out-Null
        Copy-Item -LiteralPath $file -Destination (Join-Path $t 'installer')
        # Optional pre-/post-install scripts (e.g. RustDesk clean-local before, direct-IP after; TeamViewer LAN accept).
        foreach ($hook in @('pre_script', 'post_script')) {
            if (($i.PSObject.Properties.Name -contains $hook) -and $i.$hook) {
                $scriptsDir = Join-Path $t 'scripts'
                if (-not (Test-Path $scriptsDir)) { New-Item -ItemType Directory -Path $scriptsDir | Out-Null }
                Copy-Item -LiteralPath (Join-Path $repo "samples\demo-scripts\$($i.$hook)") -Destination $scriptsDir
                $m.$hook = $i.$hook; $m.script_timeout_sec = 120
            }
        }
        [System.IO.File]::WriteAllText((Join-Path $t 'manifest.json'), ($m | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding $false))
        & $packager add-package $appDir $t --user $Admin --password $plain
        if ($LASTEXITCODE -ne 0) { throw "Packager add-package thất bại cho $($i.id) (mã $LASTEXITCODE)" }
    }
    finally { Remove-Item -LiteralPath $t -Recurse -Force -ErrorAction SilentlyContinue }
}

$fingerprint = $null
try {
    if ($InitVault) {
        & $packager init $appDir --user $Admin --password $plain
        if ($LASTEXITCODE -ne 0) { throw "Packager init thất bại (mã $LASTEXITCODE)" }

        if ($WithDemo -and $DemoSet -eq 'test') {
            $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('SI_demo_' + [guid]::NewGuid().ToString('N'))
            try {
                Copy-Item -LiteralPath (Join-Path $repo 'samples\demo-zip') -Destination $tmp -Recurse
                $instDir = Join-Path $tmp 'installer'
                New-Item -ItemType Directory -Path $instDir | Out-Null
                Add-Type -AssemblyName System.IO.Compression
                Add-Type -AssemblyName System.IO.Compression.FileSystem
                $zip = [System.IO.Compression.ZipFile]::Open((Join-Path $instDir 'app.zip'), 'Create')
                try {
                    $e = $zip.CreateEntry('readme.txt')
                    $w = New-Object System.IO.StreamWriter($e.Open())
                    $w.Write('SecureInstaller demo')
                    $w.Dispose()
                }
                finally { $zip.Dispose() }

                & $packager add-package $appDir $tmp --user $Admin --password $plain
                if ($LASTEXITCODE -ne 0) { throw "Packager add-package thất bại (mã $LASTEXITCODE)" }
            }
            finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }

            & $packager add-package $appDir (Join-Path $repo 'samples\demo-script') --user $Admin --password $plain
            if ($LASTEXITCODE -ne 0) { throw "Packager add-package thất bại cho demo-script (mã $LASTEXITCODE)" }
        }

        if ($WithDemo) {
            $prefix = if ($DemoSet -eq 'office') { 'office' } else { 'demo' }
            $listFile = Join-Path $repo "samples\$prefix-installers.json"
            $bundleFile = Join-Path $repo "samples\$prefix-bundle.json"

            # Bộ cài thật từ nhà phát hành; không có mạng thì chỉ giữ các gói offline ở trên.
            $online = $true
            try { & (Join-Path $PSScriptRoot 'fetch-demo-installers.ps1') -Out $DemoCache -ListFile $listFile }
            catch { $online = $false; Write-Warning "Không tải được bộ cài demo ($($_.Exception.Message)). Chỉ thêm các phần mềm offline." }
            if ($online) {
                $list = Get-Content $listFile -Raw -Encoding UTF8 | ConvertFrom-Json
                foreach ($i in $list) { Add-DemoInstaller $i (Join-Path $DemoCache $i.file) }
                & $packager add-bundle $appDir $bundleFile --user $Admin --password $plain
                if ($LASTEXITCODE -ne 0) { throw "Packager add-bundle thất bại (mã $LASTEXITCODE)" }
            }

            & $packager add-user $appDir nguoidung --role user --new-password $plain --user $Admin --password $plain
            if ($LASTEXITCODE -ne 0) { throw "Packager add-user thất bại (mã $LASTEXITCODE)" }
        }

        $fingerprint = (& $packager fingerprint $appDir | Out-String).Trim()
        if ($LASTEXITCODE -ne 0) { throw "Packager fingerprint thất bại (mã $LASTEXITCODE)" }
    }
}
finally { $plain = $null }

# The 120 MB budget is for the program only: not the vault (it grows with the software added) nor tools\BCU (third-party, ~200 MB).
$sizeMb = [math]::Round(((Get-ChildItem -LiteralPath $appDir -Recurse -File |
    Where-Object { -not $_.FullName.StartsWith($vaultDir + '\', [StringComparison]::OrdinalIgnoreCase) -and
                   -not $_.FullName.StartsWith($bcuDir + '\', [StringComparison]::OrdinalIgnoreCase) } |
    Measure-Object Length -Sum).Sum) / 1MB)
Write-Host ('Dung lượng chương trình (không tính kho): {0:N0} MB' -f $sizeMb)
if ($sizeMb -gt 120) { throw ('Bản build vượt 120 MB ({0} MB)' -f $sizeMb) }

Write-Host ''
Write-Host "Hoàn tất. Thư mục portable: $appDir"
Write-Host "Bộ quản trị (file Excel mẫu, script mẫu; không phát cho máy trạm): $adminDir"
if ($fingerprint) { Write-Host "Mã kho (hiện trong trang Quản trị): $fingerprint" }
if ($WithDemo) {
    Write-Host "Lưu ý: tài khoản 'nguoidung' dùng cùng mật khẩu với '$Admin', CHỈ để thử nghiệm. Hãy xóa trước khi phát hành:"
    Write-Host "  tools\SecureInstaller.Packager.exe remove-user . nguoidung --user $Admin"
}
Write-Host 'Bước tiếp theo:'
Write-Host '  1. Chép nguyên thư mục SecureInstaller vào USB (hoặc nơi khác) và chạy SecureInstaller.exe (cần quyền quản trị).'
if (-not $InitVault) {
    Write-Host '  2. Chưa có kho: chạy lại với -InitVault, hoặc tools\SecureInstaller.Packager.exe init . --user <admin>'
}
else {
    Write-Host '  2. Thêm phần mềm: tools\SecureInstaller.Packager.exe add-package . <thư mục phần mềm> --user <admin>'
}
Write-Host '  3. Làm theo docs\e2e-checklist.md để kiểm thử trên máy ảo.'
