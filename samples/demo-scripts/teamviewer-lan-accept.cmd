@echo off
rem Incoming LAN connections = accept exclusively.
rem Verified on TeamViewer 15.83.7 by diffing the registry around the GUI change:
rem General_DirectLAN=2 is "accept"; "accept exclusively" adds LanOnly=1.
reg add "HKLM\SOFTWARE\TeamViewer" /v General_DirectLAN /t REG_DWORD /d 2 /f
reg add "HKLM\SOFTWARE\TeamViewer" /v LanOnly /t REG_DWORD /d 1 /f
net stop TeamViewer >nul 2>&1
net start TeamViewer >nul 2>&1
exit /b 0
