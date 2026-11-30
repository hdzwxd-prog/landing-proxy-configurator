@echo off
setlocal
set "HTTP_PROXY=http://127.0.0.1:28485"
set "HTTPS_PROXY=%HTTP_PROXY%"
set "ALL_PROXY=%HTTP_PROXY%"
set "NO_PROXY=localhost,127.0.0.1,::1"
set "DISABLE_AUTOUPDATER=1"
set "BROWSER=%~dp0LoginBrowser.exe"
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0Check-Entry.ps1"
if errorlevel 1 exit /b 1
"C:\Xiangdong\ClaudeLanding\claude.exe" %*
exit /b %errorlevel%
