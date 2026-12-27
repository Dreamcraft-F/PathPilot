@echo off
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\publish.ps1" %*
if %ERRORLEVEL% NEQ 0 (
    echo.
    echo 构建失败，请检查上方错误信息。
    pause
    exit /b %ERRORLEVEL%
)
echo.
pause
