@echo off
rem Xoa ban RustDesk tu giai nen con sot o %LocalAppData% cua moi nguoi dung.
rem Neu con, "rustdesk.exe --silent-install" chi chay ban portable va bo qua buoc cai he thong
rem (khong tao Program Files / khoa go / shortcut). Day la buoc truoc khi cai, chay best-effort.
for /d %%U in ("%SystemDrive%\Users\*") do if exist "%%U\AppData\Local\RustDesk" rd /s /q "%%U\AppData\Local\RustDesk"
exit /b 0
