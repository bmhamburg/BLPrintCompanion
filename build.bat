@echo off
echo.
echo  ==========================================
echo   BL Print Companion - Build
echo  ==========================================
echo.

set SIGN_FLAG=
set /p SIGN_CHOICE= Signieren? (j/n, Enter = n):

if /i "%SIGN_CHOICE%"=="j" (
    echo  Signierung aktiviert.
    set SIGN_FLAG=-Sign
) else (
    echo  Signierung uebersprungen.
)

echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %SIGN_FLAG%
pause
