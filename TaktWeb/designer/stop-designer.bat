@echo off
rem Stops the Takt Web Designer server. Save your changes first (Ctrl+S).
chcp 65001 >nul
setlocal
cd /d "%~dp0"
if not defined TAKT_DESIGNER_LANGUAGE set "TAKT_DESIGNER_LANGUAGE=en"
if "%TAKT_DESIGNER_LANGUAGE%"=="cs" (
  set "M_NODE=Node.js nebyl nalezen."
  set "M_NONE=Server Designeru neběží."
  set "M_OTHER=Na portu neběží Designer spuštěný tímto BATem. Nic nezastavuji."
  set "M_STOPPED=Server Designeru je zastavený."
) else (
  set "M_NODE=Node.js was not found."
  set "M_NONE=The Designer server is not running."
  set "M_OTHER=The Designer started by this file does not use the port. Nothing was stopped."
  set "M_STOPPED=The Designer server has stopped."
)
where node >nul 2>nul || (echo %M_NODE% & exit /b 1)
set "PORT="
for /f "delims=" %%P in ('node launch-port.mjs %*') do set "PORT=%%P"
if not defined PORT exit /b 1
set "DESIGNER_SCRIPT=%~dp0server.mjs"
powershell -NoProfile -Command ^
  "$c = Get-NetTCPConnection -LocalPort %PORT% -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1;" ^
  "if (-not $c) { Write-Host $env:M_NONE; Start-Sleep -Seconds 2; exit 0 }" ^
  "$p = Get-Process -Id $c.OwningProcess -ErrorAction SilentlyContinue;" ^
  "$cmd = (Get-CimInstance Win32_Process -Filter ('ProcessId=' + $c.OwningProcess) -ErrorAction SilentlyContinue).CommandLine;" ^
  "if ($p.ProcessName -ne 'node' -or -not $cmd -or $cmd.IndexOf($env:DESIGNER_SCRIPT, [StringComparison]::OrdinalIgnoreCase) -lt 0) { Write-Host $env:M_OTHER; exit 1 }" ^
  "Stop-Process -Id $p.Id; Write-Host $env:M_STOPPED" ^
  "; Start-Sleep -Seconds 2"
