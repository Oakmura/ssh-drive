@echo off
rem SSH Drive build: Windows built-in C# compiler (.NET Framework 4.8), no SDK needed.
rem Output: build\SshDrive.exe, build\SshDriveSetup.exe (installer with WinFsp and SSHFS-Win inside)
rem Usage: build.bat          build both
rem        build.bat app      build only SshDrive.exe
rem        build.bat setup    build only SshDriveSetup.exe from the existing build\SshDrive.exe
rem CI uses the two stages so SshDrive.exe can be signed before it is packed into the installer.
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set REFS=/r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll
set OPTS=/nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu /win32icon:assets\ssh-drive.ico /win32manifest:src\app.manifest
if not exist build mkdir build
if not exist redist mkdir redist

rem Official, unmodified installers from the WinFsp and SSHFS-Win release pages
if not exist redist\winfsp.msi curl.exe -fL -o redist\winfsp.msi https://github.com/winfsp/winfsp/releases/download/v2.1/winfsp-2.1.25156.msi || goto :fail
if not exist redist\sshfs-win.msi curl.exe -fL -o redist\sshfs-win.msi https://github.com/winfsp/sshfs-win/releases/download/v3.5.20357/sshfs-win-3.5.20357-x64.msi || goto :fail

if /i "%~1"=="setup" goto :setup
"%CSC%" %OPTS% %REFS% /out:build\SshDrive.exe ^
  /resource:assets\ssh-drive.ico,ssh-drive.ico /resource:assets\tray-ok.png,tray-ok.png ^
  /resource:assets\tray-part.png,tray-part.png /resource:assets\tray-none.png,tray-none.png ^
  src\SshDrive.cs || goto :fail

if /i "%~1"=="app" goto :done

:setup
if not exist build\SshDrive.exe echo build\SshDrive.exe missing, run "build.bat app" first & goto :fail
"%CSC%" %OPTS% %REFS% /out:build\SshDriveSetup.exe ^
  /resource:build\SshDrive.exe,SshDrive.exe /resource:redist\winfsp.msi,winfsp.msi ^
  /resource:redist\sshfs-win.msi,sshfs-win.msi ^
  src\SshDriveSetup.cs || goto :fail

:done
echo OK
exit /b 0
:fail
echo BUILD FAILED
exit /b 1
