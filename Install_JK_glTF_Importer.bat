@echo off
title JK glTF 2.0 Importer - Auto Installer
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"
echo.
if %ERRORLEVEL% NEQ 0 (
    echo [ERROR] Installation failed with exit code %ERRORLEVEL%.
) else (
    echo [OK] Installation finished successfully.
)
pause
