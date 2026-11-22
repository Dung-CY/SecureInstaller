# "rustdesk.exe --silent-install" returns at once and installs in the background: wait for the install to finish
# (Program Files + Uninstall key) before touching anything, otherwise stopping rustdesk below kills the installer.
$exe = "$env:ProgramFiles\RustDesk\rustdesk.exe"
$key = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RustDesk"
$deadline = (Get-Date).AddSeconds(180)
while (-not ((Test-Path $exe) -and (Test-Path $key)) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 2 }
if (-not ((Test-Path $exe) -and (Test-Path $key))) { Write-Output "RustDesk chua cai xong sau 180 giay"; exit 1 }
Start-Sleep -Seconds 5
$f = "$env:APPDATA\RustDesk\config\RustDesk2.toml"
Get-Process rustdesk -ErrorAction SilentlyContinue | Stop-Process -Force
New-Item -ItemType Directory -Force (Split-Path $f) | Out-Null
$c = if (Test-Path $f) { Get-Content $f -Raw } else { "" }
if ($c -notmatch "(?m)^\s*direct-server\s*=") {
    if ($c -match "(?m)^\[options\]") { $c = $c -replace "(?m)^\[options\]", "[options]`r`ndirect-server = 'Y'" }
    else { $c = $c.TrimEnd() + "`r`n[options]`r`ndirect-server = 'Y'`r`n" }
    Set-Content $f $c -Encoding utf8
}
