@echo off
rem CAI KASPERSKY (Network Agent + KES + Endpoint Agent) - dung lam FILE CAI cua mot goi.
rem Goi: File cai = file nay. "Them thu muc" 2 thu muc kes va kea; "File di kem" = networkagent.msi
rem (giu nguyen cau truc nhu thu muc bo cai goc). Sua dia chi may chu o dong SERVER duoi day.
rem Moi buoc loi se dung lai va bao ma loi (1603 = loi cai, 1638 = da co ban khac, phai go truoc).

set SERVER=192.168.1.10
cd /d "%~dp0"

echo [1/3] Cai dat NetworkAgent
msiexec /i "networkagent.msi" EULA=1 SERVERADDRESS=%SERVER% /qn /norestart
call :kiemtra NetworkAgent || exit /b 1

echo [2/3] Cai dat KES
msiexec /i "kes\kes_win.msi" EULA=1 KSN=1 PRIVACYPOLICY=1 SKIPPRODUCTCHECK=1 /qn /norestart
call :kiemtra KES || exit /b 1

echo [3/3] Cai dat EndpointAgent
msiexec /i "kea\endpointagent.msi" EULA=1 PRIVACYPOLICY=1 /qn /norestart
call :kiemtra EndpointAgent || exit /b 1

echo Xong. Nen khoi dong lai may.
exit /b 0

:kiemtra
set rc=%errorlevel%
if "%rc%"=="0" exit /b 0
if "%rc%"=="3010" exit /b 0
if "%rc%"=="1641" exit /b 0
echo LOI: %1 tra ve ma %rc%
exit /b 1
