$f = "$env:APPDATA\RustDesk\config\RustDesk2.toml"
Get-Process rustdesk -ErrorAction SilentlyContinue | Stop-Process -Force
New-Item -ItemType Directory -Force (Split-Path $f) | Out-Null
$c = if (Test-Path $f) { Get-Content $f -Raw } else { "" }
if ($c -notmatch "(?m)^\s*direct-server\s*=") {
    if ($c -match "(?m)^\[options\]") { $c = $c -replace "(?m)^\[options\]", "[options]`r`ndirect-server = 'Y'" }
    else { $c = $c.TrimEnd() + "`r`n[options]`r`ndirect-server = 'Y'`r`n" }
    Set-Content $f $c -Encoding utf8
}
