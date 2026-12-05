@echo off
rem Regenerate docs\screenshots from the demo config in docs\demo (no real servers, no window focus).
setlocal
cd /d "%~dp0"
set T=%TEMP%\ssh-drive-shot
if exist "%T%" rmdir /s /q "%T%"
mkdir "%T%"
copy /y build\SshDrive.exe "%T%\" >nul || exit /b 1
copy /y docs\demo\connections.json "%T%\" >nul
"%T%\SshDrive.exe" --shot "%~dp0docs\screenshots"
