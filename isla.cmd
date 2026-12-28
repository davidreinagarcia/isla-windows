@echo off
setlocal
rem Started from PowerShell 7, Windows PowerShell would look for its modules in the wrong place.
set "PSModulePath="
powershell -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\isla.ps1" %*
exit /b %errorlevel%
