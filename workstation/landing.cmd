@echo off
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "%~dp0Manage-Landing.ps1" %*
exit /b %errorlevel%
