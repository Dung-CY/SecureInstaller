@echo off
rem Incoming LAN connections = accept exclusively
reg add "HKLM\SOFTWARE\TeamViewer" /v General_DirectLAN /t REG_DWORD /d 2 /f
net stop TeamViewer >nul 2>&1
net start TeamViewer >nul 2>&1
exit /b 0
