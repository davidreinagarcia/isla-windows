@echo off
powershell -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\isla.ps1" %*
exit /b %errorlevel%
