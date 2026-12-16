# Tạo kho bản chính thức 1.0 trong một thư mục SecureInstaller đã build (build-portable.ps1, KHÔNG -InitVault).
# Chỉ đọc bộ cài (bảng MSI, chữ ký số), không chạy file nào. Kho tạo ở đây rồi đưa lên máy chủ bằng DUA-KHO-LEN.cmd.
# Việc làm tay sau đó (cần giao diện): Quản trị › "Nhập gói cập nhật…" chọn gói driver phổ biến (CapNhat-*.zip, 33 driver); "Tạo tài khoản cho các đơn vị" sau khi đưa kho lên máy chủ.
param(
    [Parameter(Mandatory = $true)][string]$Root,          # ...\SecureInstaller (có tools\SecureInstaller.Packager.exe)
    [Parameter(Mandatory = $true)][string]$KscAddress,    # địa chỉ máy chủ Kaspersky Security Center
    [string]$Admin = 'admin',
    [string]$AdminPassword,                               # bỏ trống = hỏi khi chạy
    [string]$Cache,                                       # mặc định samples\.cache\installers
    [string]$Vgca = 'D:\VGCASignServiceSetup.msi',
    [string]$Bit4id = "$env:USERPROFILE\Downloads\bit4id_xpki_1.4.10.839-ng-user-vgca-csp12-pkimgr-bwc\bit4id_xpki_1.4.10.839-ng-user-vgca-csp12-pkimgr-bwc.exe",
    [string]$Naps2 = 'D:\SI-naps2\tai-ve\naps2-8.6.1-win-x64.msi',
    [string]$NetAgent = 'D:\SI-kaspersky\nagent-17\exec',
    [string]$Kes = 'D:\SI-kaspersky\giai-nen-14.2',
    [string]$Drivers = 'D:\SI-driver-pho-bien\goi-cai-rieng',
    [string]$Units = 'D:\Claude Code\don-vi-phu-tho-148.csv'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Cache) { $Cache = Join-Path $repo 'samples\.cache\installers' }
$Root = [IO.Path]::GetFullPath($Root)
$packager = Join-Path $Root 'tools\SecureInstaller.Packager.exe'
if (-not (Test-Path -LiteralPath $packager)) { throw "Không thấy $packager (build trước bằng build-portable.ps1)." }
if (Test-Path -LiteralPath (Join-Path $Root 'vault')) { throw "Đã có kho tại $Root\vault. Script không ghi đè kho." }
foreach ($f in $Vgca, $Bit4id, $Naps2, "$NetAgent\Kaspersky Network Agent.msi", "$Kes\kes_win.msi", $Units) {
    if (-not (Test-Path -LiteralPath $f)) { throw "Không thấy $f" }
}
foreach ($f in $Vgca, $Bit4id, $Naps2, "$NetAgent\Kaspersky Network Agent.msi", "$Kes\kes_win.msi") {
    $s = Get-AuthenticodeSignature -LiteralPath $f
    if ($s.Status -ne 'Valid') { throw "Chữ ký số không hợp lệ ($($s.Status)): $f" }
}

if (-not $AdminPassword) {
    $s1 = Read-Host -AsSecureString "Mật khẩu cho quản trị viên '$Admin'"
    $s2 = Read-Host -AsSecureString 'Nhập lại mật khẩu'
    $p1 = [Net.NetworkCredential]::new('', $s1).Password; $p2 = [Net.NetworkCredential]::new('', $s2).Password
    if ($p1 -ne $p2) { throw 'Hai mật khẩu không khớp.' }
    if (-not $p1) { throw 'Mật khẩu không được để trống.' }
    $AdminPassword = $p1; $p1 = $p2 = $null
}
# Windows PowerShell 5.1 làm hỏng dấu " khi truyền cho exe, kho sẽ nhận mật khẩu khác.
if ($AdminPassword.Contains('"')) { throw 'Mật khẩu không được chứa dấu ngoặc kép (")' }

function Invoke-Packager {
    & $packager @args --user $Admin --password $AdminPassword
    if ($LASTEXITCODE -ne 0) { throw "Packager $($args[0]) thất bại (mã $LASTEXITCODE)" }
}
function Get-MsiProp([string]$msi, [string]$name) {
    $wi = New-Object -ComObject WindowsInstaller.Installer
    $db = $wi.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $wi, @($msi, 0))
    $v = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, @("SELECT Value FROM Property WHERE Property='$name'"))
    $v.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $v, $null) | Out-Null
    $r = $v.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $v, $null)
    $r.GetType().InvokeMember('StringData', 'GetProperty', $null, $r, @(1))
}
# "Công dụng" dưới tên gói (manifest: description), theo mã gói.
$Desc = @{
    '7zip' = 'Nén, giải nén file (zip, rar, 7z)'; 'chrome' = 'Trình duyệt web'; 'edge' = 'Trình duyệt web của Windows'
    'libreoffice' = 'Soạn văn bản, bảng tính, trình chiếu'; 'unikey' = 'Gõ tiếng Việt'; 'rustdesk' = 'Điều khiển máy tính từ xa'
    'teamviewer' = 'Điều khiển máy tính từ xa'; 'vgca-sign-service' = 'Ký số văn bản bằng chứng thư số'
    'bit4id-xpki' = 'Nhận USB token chữ ký số'; 'naps2' = 'Quét tài liệu từ máy scan ra PDF'
    'kaspersky-network-agent' = 'Nối máy về máy chủ quản lý Kaspersky (KSC)'; 'kaspersky-kes' = 'Diệt virus, bảo vệ máy'
}
# $files: tên trong gói (installer\... hoặc scripts\...) => đường dẫn nguồn; một thư mục được chép cả cây.
function Add-Pkg([hashtable]$m, [hashtable]$files) {
    if ($Desc[$m.id]) { $m.description = $Desc[$m.id] }
    $t = Join-Path ([IO.Path]::GetTempPath()) ('SI_kho_' + [guid]::NewGuid().ToString('N'))
    try {
        foreach ($k in $files.Keys) {
            $dest = Join-Path $t $k
            New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
            Copy-Item -LiteralPath $files[$k] -Destination $dest -Recurse
        }
        [IO.File]::WriteAllText((Join-Path $t 'manifest.json'), ($m | ConvertTo-Json -Depth 6), (New-Object Text.UTF8Encoding $false))
        Invoke-Packager add-package $Root $t
    }
    finally { Remove-Item -LiteralPath $t -Recurse -Force -ErrorAction SilentlyContinue }
}

try {
    Invoke-Packager init $Root

    # 1. Phần mềm văn phòng (bản ghim trong samples\office-installers.json, SHA-256 kiểm lại khi tải).
    & (Join-Path $PSScriptRoot 'fetch-demo-installers.ps1') -Out $Cache -ListFile (Join-Path $repo 'samples\office-installers.json')
    $extraScripts = @{ unikey = @{ post_script = '5-unikey-sau-cai.ps1'; uninstall_script = '6-unikey-go-cai.ps1' } }
    foreach ($i in (Get-Content (Join-Path $repo 'samples\office-installers.json') -Raw -Encoding UTF8 | ConvertFrom-Json)) {
        $file = Join-Path $Cache $i.file
        $kind = ([string]$i.kind).ToLowerInvariant()
        $m = [ordered]@{ id = $i.id; name = $i.name; version = $i.version; installer_file = $i.file
                         installer_kind = $(if ($kind -eq 'exe') { 'unknown' } else { $kind }); detect = @{ display_name_regex = $i.display_regex } }
        if ($kind -eq 'msi') { $m.installer_type = 'msi'; $m.detect.product_code = Get-MsiProp $file 'ProductCode' }
        elseif ($kind -eq 'zip') { $m.installer_type = 'zip'; $m.target_dir = $i.target_dir }
        else {
            $m.installer_type = 'exe'
            $m.silent_args = if ($i.silent_args) { $i.silent_args } else { switch ($kind) { 'inno' { '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' } 'nsis' { '/S' } 'burn' { '/quiet /norestart' } } }
        }
        $files = @{ "installer\$($i.file)" = $file }
        foreach ($hook in 'pre_script', 'post_script') {
            if ($i.$hook) { $m.$hook = $i.$hook; $files["scripts\$($i.$hook)"] = Join-Path $repo "samples\demo-scripts\$($i.$hook)" }
        }
        if ($extraScripts[$i.id]) {
            foreach ($e in $extraScripts[$i.id].GetEnumerator()) { $m[$e.Key] = $e.Value; $files["scripts\$($e.Value)"] = Join-Path $repo "samples\Script-mau\$($e.Value)" }
        }
        if ($m.Contains('pre_script') -or $m.Contains('post_script') -or $m.Contains('uninstall_script')) { $m.script_timeout_sec = 120 }
        Add-Pkg $m $files
    }
    Invoke-Packager add-bundle $Root (Join-Path $repo 'samples\office-bundle.json')

    # 2. Ký số: VGCASignService (cấu hình TSA/OCSP sau khi cài) và Bit4id xPKI.
    Add-Pkg ([ordered]@{ id = 'vgca-sign-service'; name = 'VGCASignService'; version = (Get-MsiProp $Vgca 'ProductVersion')
                         installer_type = 'msi'; installer_kind = 'msi'; installer_file = (Split-Path $Vgca -Leaf)
                         detect = @{ display_name_regex = '^VGCASignService'; product_code = (Get-MsiProp $Vgca 'ProductCode') }
                         post_script = 'vgca-cauhinh.cmd'; script_timeout_sec = 120 }) `
        @{ "installer\$(Split-Path $Vgca -Leaf)" = $Vgca; 'scripts\vgca-cauhinh.cmd' = (Join-Path $repo 'samples\demo-scripts\vgca-cauhinh.cmd') }
    Add-Pkg ([ordered]@{ id = 'bit4id-xpki'; name = 'Bit4id xPKI (Universal MW)'; version = '1.4.10.839'
                         installer_type = 'exe'; installer_kind = 'nsis'; installer_file = (Split-Path $Bit4id -Leaf); silent_args = '/S'
                         detect = @{ display_name_regex = '(?i)bit4id|Universal\s+MW' } }) `
        @{ "installer\$(Split-Path $Bit4id -Leaf)" = $Bit4id }

    # 3. NAPS2 (phần mềm scan mặc định) và cấu hình của nó trong DuLieu\naps2.
    $n = Get-Content (Join-Path $repo 'samples\naps2\manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $n.installer_file = Split-Path $Naps2 -Leaf; $n.version = Get-MsiProp $Naps2 'ProductVersion'
    $nm = [ordered]@{}; foreach ($p in $n.PSObject.Properties) { $nm[$p.Name] = $p.Value }
    Add-Pkg $nm @{ "installer\$(Split-Path $Naps2 -Leaf)" = $Naps2 }
    New-Item -ItemType Directory -Force (Join-Path $Root 'DuLieu\naps2') | Out-Null
    Copy-Item (Join-Path $repo 'samples\naps2\appsettings.xml') (Join-Path $Root 'DuLieu\naps2') -Force

    # 4. Kaspersky: Network Agent (trỏ về KSC) rồi KES; bộ "Kaspersky" cài đúng thứ tự đó.
    $na = Join-Path ([IO.Path]::GetTempPath()) ('SI_7a_' + [guid]::NewGuid().ToString('N') + '.ps1')
    $txt = [IO.File]::ReadAllText((Join-Path $repo 'samples\Script-mau\7a-cai-network-agent.ps1'))
    if ($txt -notmatch '(?m)^\$server = "[^"]*"') { throw 'Không thấy dòng $server trong 7a-cai-network-agent.ps1' }
    $txt = [regex]::Replace($txt, '(?m)^\$server = "[^"]*"', ('$server = "' + $KscAddress.Trim() + '"'), 1)
    [IO.File]::WriteAllText($na, $txt, (New-Object Text.UTF8Encoding $true))
    try {
        Add-Pkg ([ordered]@{ id = 'kaspersky-network-agent'; name = 'Kaspersky Network Agent'; version = (Get-MsiProp "$NetAgent\Kaspersky Network Agent.msi" 'ProductVersion')
                             installer_type = 'script'; installer_kind = 'script'; installer_file = '7a-cai-network-agent.ps1'; timeout_sec = 1800
                             detect = @{ display_name_regex = '^Kaspersky.*Network\s+Agent' } }) `
            @{ 'scripts\7a-cai-network-agent.ps1' = $na; 'scripts\nagent' = $NetAgent }
    }
    finally { Remove-Item -LiteralPath $na -Force -ErrorAction SilentlyContinue }
    Add-Pkg ([ordered]@{ id = 'kaspersky-kes'; name = 'Kaspersky Endpoint Security'; version = (Get-MsiProp "$Kes\kes_win.msi" 'ProductVersion')
                         installer_type = 'script'; installer_kind = 'script'; installer_file = '7b-cai-kes.ps1'; timeout_sec = 3600
                         detect = @{ display_name_regex = '^Kaspersky\s+Endpoint\s+Security' } }) `
        @{ 'scripts\7b-cai-kes.ps1' = (Join-Path $repo 'samples\Script-mau\7b-cai-kes.ps1'); 'scripts\kes' = $Kes }
    $b = Join-Path ([IO.Path]::GetTempPath()) ('SI_bo_' + [guid]::NewGuid().ToString('N') + '.json')
    [IO.File]::WriteAllText($b, (@{ id = 'kaspersky'; name = 'Kaspersky'; description = 'Network Agent (nối về KSC) rồi Kaspersky Endpoint Security'
                                   items = @(@{ package_id = 'kaspersky-network-agent' }, @{ package_id = 'kaspersky-kes' }) } | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding $false))
    try { Invoke-Packager add-bundle $Root $b } finally { Remove-Item -LiteralPath $b -Force -ErrorAction SilentlyContinue }

    # 5. Danh sách đơn vị; mọi phần mềm hiện cho cán bộ đơn vị và khách (quản trị viên, 2026-12-16).
    Invoke-Packager import-units $Root $Units

    # 6. Hai driver chỉ có chữ ký của hãng (Canon LBP 243dw, Ricoh SP 230DNw) vào tab Driver như driver thường.
    # Ricoh: chỉ phần máy in (may-in); cổng USB phụ (cong-usb, lớp Ports) không phải driver máy in/máy scan nên không đưa vào.
    foreach ($d in 'driver-canon-lbp243\scripts\driver', 'driver-ricoh-sp230dnw\scripts\driver\may-in') { Invoke-Packager add-driver $Root "$Drivers\$d" }
    Invoke-Packager show-all $Root

    Write-Host ''
    Write-Host "Xong. Mã kho: $((& $packager fingerprint $Root | Out-String).Trim())"
    Write-Host 'Còn lại: Quản trị › "Nhập gói cập nhật…" chọn gói driver phổ biến CapNhat-*.zip (33 driver); "Tạo tài khoản cho các đơn vị" sau khi đưa kho lên máy chủ.'
}
finally { $AdminPassword = $null }
