@echo off
rem The whole common check including the browser. The window stays open, so the result can be read.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0verify.ps1" -Browser
set "result=%errorlevel%"
echo.
if "%result%"=="0" (echo Result: OK) else (echo Result: FAILED, exit code %result%)
pause
exit /b %result%
