@echo off
rem VGCASignService (cong cu ky so theo ND 30/2020): cau hinh san sau khi cai.
rem   - Su dung dich vu cap dau thoi gian (TSA): bat, dia chi http://tsa.ca.gov.vn
rem   - Cho phep kiem tra chung thu so nguoi ky qua OCSP: bat
rem Ten gia tri xac minh tren VGCASignService 2.0.45 bang cach so registry truoc/sau khi doi tren giao dien.
rem Cau hinh nam o HKCU (rieng tung tai khoan Windows): ghi ngay cho tai khoan dang cai, va dang ky
rem Active Setup de moi tai khoan khac tu nhan o lan dang nhap ke tiep (khi do script chay voi tham so peruser).
reg add "HKCU\Software\VGCA\Sign" /v USETSA /t REG_SZ /d True /f >nul
reg add "HKCU\Software\VGCA\Sign" /v TSAADDRESS /t REG_SZ /d "http://tsa.ca.gov.vn" /f >nul
reg add "HKCU\Software\VGCA\CertChecker" /v ALLOWEDOCSPFORCHECKINGSIGNINGCERT /t REG_SZ /d True /f >nul
if /i "%~1"=="peruser" exit /b 0

rem Giu mot ban script o noi moi nguoi dung doc duoc (thu muc lam viec cua SecureInstaller bi xoa sau khi cai).
set "KEEP=%ProgramData%\SecureInstaller-CauHinh\vgca-cauhinh.cmd"
if not exist "%ProgramData%\SecureInstaller-CauHinh" mkdir "%ProgramData%\SecureInstaller-CauHinh"
copy /y "%~f0" "%KEEP%" >nul
set "AS=HKLM\SOFTWARE\Microsoft\Active Setup\Installed Components\SecureInstaller-VGCA"
reg add "%AS%" /ve /d "SecureInstaller - cau hinh VGCA" /f >nul
reg add "%AS%" /v StubPath /d "cmd.exe /c \"%KEEP%\" peruser" /f >nul
reg add "%AS%" /v Version /d "1,0" /f >nul
exit /b 0
