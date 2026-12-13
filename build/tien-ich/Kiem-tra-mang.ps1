<#
.SYNOPSIS
  Kiểm tra đường mạng từ máy này tới máy chủ SecureInstaller: tên miền, mất gói, cổng, chứng chỉ, tốc độ tải.
  Chỉ đọc, không cần quyền quản trị. Địa chỉ lấy từ server.json cạnh tệp này, không có thì của chương trình đã cài.
#>
param([string]$Json)
$ErrorActionPreference = 'Stop'

function Read-ServerJson([string]$path) {
    $c = [IO.File]::ReadAllText($path) | ConvertFrom-Json
    if ($c.json) { $c = ($c.json | ConvertFrom-Json).config }   # the signed form, as an installed PC keeps it
    if (-not ($c.addresses -and $c.port -and $c.pin_sha256_b64)) { throw "$path bị hỏng hoặc không phải của SecureInstaller." }
    $c
}
function Get-Der([byte]$tag, [byte[]]$body) {
    $n = $body.Length
    $len = if ($n -lt 128) { , [byte]$n } elseif ($n -lt 256) { [byte[]](0x81, $n) } else { [byte[]](0x82, ($n -shr 8), ($n -band 255)) }
    [byte[]](@($tag) + $len + $body)
}
# Same value as CertificatePin.Of: SHA-256 of the SubjectPublicKeyInfo (.NET Framework has no call that exports it).
function Get-Pin($cert) {
    $k = $cert.PublicKey
    $alg = Get-Der 0x30 ([byte[]]([Security.Cryptography.CryptoConfig]::EncodeOID($k.Oid.Value) + $k.EncodedParameters.RawData))
    $spki = Get-Der 0x30 ([byte[]]($alg + (Get-Der 0x03 ([byte[]](@([byte]0) + $k.EncodedKeyValue.RawData)))))
    [Convert]::ToBase64String([Security.Cryptography.SHA256]::Create().ComputeHash($spki))
}
function Open-Tls([string]$address, [int]$port) {
    $tcp = New-Object Net.Sockets.TcpClient
    $sw = [Diagnostics.Stopwatch]::StartNew()
    if (-not $tcp.ConnectAsync($address, $port).Wait(5000)) { $tcp.Close(); throw 'không trả lời sau 5 giây' }
    $ms = $sw.ElapsedMilliseconds
    $tcp.ReceiveTimeout = 15000; $tcp.SendTimeout = 15000
    $ssl = New-Object Net.Security.SslStream($tcp.GetStream(), $false, { $true })   # only to read the certificate: the pin is compared below
    try { $ssl.AuthenticateAsClient($address, $null, [Security.Authentication.SslProtocols]::Tls12, $false) }
    catch { $tcp.Close(); throw "cổng mở nhưng không nói chuyện HTTPS được ($($_.Exception.GetBaseException().Message))" }
    [pscustomobject]@{ Tcp = $tcp; Ssl = $ssl; Ms = $ms; Cert = (New-Object Security.Cryptography.X509Certificates.X509Certificate2 $ssl.RemoteCertificate) }
}
# One GET on an open connection; gives the whole reply, headers included.
function Get-Reply($c, [string]$address, [string]$path) {
    $q = [Text.Encoding]::ASCII.GetBytes("GET $path HTTP/1.1`r`nHost: $address`r`nConnection: close`r`n`r`n")
    $c.Ssl.Write($q, 0, $q.Length)
    $text = (New-Object IO.StreamReader($c.Ssl, [Text.Encoding]::UTF8)).ReadToEnd()
    $c.Tcp.Close()
    $text
}
function Write-Ok([string]$t) { Write-Host '  [ĐẠT]  ' -ForegroundColor Green -NoNewline; Write-Host $t }
function Write-Bad([string]$t, [string]$fix) { Write-Host '  [LỖI]  ' -ForegroundColor Red -NoNewline; Write-Host $t; if ($fix) { Write-Host "         Cách xử lý: $fix" -ForegroundColor Yellow } }
function Write-Note([string]$t) { Write-Host '  [LƯU Ý] ' -ForegroundColor Yellow -NoNewline; Write-Host $t }

function Test-Address([string]$address, [int]$port, [string]$pin) {
    Write-Host ''; Write-Host "Địa chỉ $address, cổng $port" -ForegroundColor Cyan
    $ip = $null
    if (-not [Net.IPAddress]::TryParse($address, [ref]$ip)) {
        try { Write-Ok "Tên này trỏ tới: $(([Net.Dns]::GetHostAddresses($address) | ForEach-Object { $_.IPAddressToString }) -join ', ')" }
        catch { Write-Bad 'Không tìm ra địa chỉ IP của tên này.' 'xem lại DNS của máy, hoặc thêm IP của máy chủ vào danh sách địa chỉ.'; return $false }
    }
    $p = New-Object Net.NetworkInformation.Ping; $times = @()
    foreach ($i in 1..10) { try { $r = $p.Send($address, 1000); if ($r.Status -eq 'Success') { $times += $r.RoundtripTime } } catch { } }
    if ($times.Count -eq 10) { Write-Ok ('Mạng ổn định, trễ trung bình {0:0.#} ms.' -f ($times | Measure-Object -Average).Average) }
    elseif ($times.Count) { Write-Note "Mất $(10 - $times.Count)/10 gói tin: dây mạng, Wi-Fi hoặc bộ chia mạng chập chờn." }
    else { Write-Note 'Không trả lời ping (nhiều nơi chặn ping nên chưa phải là lỗi).' }

    try { $c = Open-Tls $address $port }
    catch {
        Write-Bad "Không nối được cổng ${port}: $($_.Exception.GetBaseException().Message)" 'trên máy chủ chạy MAY-CHU.cmd › Kiểm tra; nếu đi qua proxy thì kiểm tra proxy đã chuyển tiếp cổng này (CAI-PROXY.sh).'
        return $false
    }
    Write-Ok "Cổng $port mở ($($c.Ms) ms)."
    if ((Get-Pin $c.Cert) -cne $pin) {
        $c.Tcp.Close()
        Write-Bad "Chứng chỉ nhận được không phải của máy chủ SecureInstaller ($($c.Cert.Subject))." 'nếu đi qua proxy: proxy đang tự mở HTTPS, phải cho chuyển tiếp nguyên kết nối (CAI-PROXY.sh). Nếu vừa đổi chứng chỉ: chép server.json mới.'
        return $false
    }
    Write-Ok 'Đúng chứng chỉ của máy chủ.'
    $r = Get-Reply $c $address '/api/ping'
    if ($r -notmatch '^HTTP/1\.1 200') { Write-Bad 'Máy chủ không trả lời đúng.' 'khởi động lại dịch vụ SecureInstallerServer trên máy chủ.'; return $false }
    Write-Ok 'Máy chủ SecureInstaller trả lời.'

    # Speed: the program's own update package, which every PC may download without logging in.
    $r = Get-Reply (Open-Tls $address $port) $address '/api/app/latest'
    if ((Test-Path "$env:SystemRoot\System32\curl.exe") -and $r -match '^HTTP/1\.1 200' -and $r -match 'version[^0-9]{1,12}([0-9]+(\.[0-9]+){1,3})') {
        # curl ships with Windows 10 1803+; .NET Framework's own TLS stream is slower than a gigabit network
        $bps = [double](& "$env:SystemRoot\System32\curl.exe" -sk -m 5 -o NUL -w '%{speed_download}' "https://${address}:$port/api/app/package/$($Matches[1])")
        if ($bps -gt 0) { Write-Ok ('Tốc độ tải: {0:0.#} MB/giây ({1:0} Mbps).' -f ($bps / 1MB), ($bps * 8 / 1e6)) }
    } else { Write-Note 'Không đo tốc độ: máy chủ chưa có gói cập nhật SecureInstaller nào để tải thử, hoặc Windows quá cũ.' }
    return $true
}

if ($MyInvocation.InvocationName -eq '.') { return }   # dot-sourced by the other scripts: only the functions

try {
    if (-not $Json) {
        $Json = @((Join-Path $PSScriptRoot 'server.json'), (Join-Path $env:ProgramFiles 'SecureInstaller\server.json')) |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (-not $Json) { throw 'Chưa có server.json. Hãy chép server.json của máy chủ vào cạnh tệp này.' }
    }
    $cfg = Read-ServerJson $Json
    Write-Host "Kiểm tra từ máy $env:COMPUTERNAME, dùng $Json"
    $good = @($cfg.addresses | Where-Object { Test-Address $_ $cfg.port $cfg.pin_sha256_b64 })
    Write-Host ''
    if ($good.Count) { Write-Host "KẾT LUẬN: dùng được. Máy trạm sẽ đi qua $($good[0])." -ForegroundColor Green }
    else { Write-Host 'KẾT LUẬN: máy này chưa nối được tới máy chủ. Xem các dòng [LỖI] ở trên.' -ForegroundColor Red; exit 1 }
}
catch { Write-Host "LỖI: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
