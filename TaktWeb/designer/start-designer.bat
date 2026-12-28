@echo off
rem Starts the Takt Web Designer server (unless it is running) and opens the Designer in a Chrome window.
rem Takes the options of the server, e.g.:  start-designer.bat --project "D:\Projects\House"
chcp 65001 >nul
setlocal
cd /d "%~dp0"
if not defined TAKT_DESIGNER_LANGUAGE set "TAKT_DESIGNER_LANGUAGE=en"
if "%TAKT_DESIGNER_LANGUAGE%"=="cs" (
  set "M_NODE=Node.js nebyl nalezen. Nainstalujte Node.js 20 nebo novější."
  set "M_START=Spouštím server Designeru na portu"
  set "M_FAILED=Server se nespustil. Podívejte se do jeho okna na hlavním panelu."
  set "M_RUNNING=Server už běží; další volby se nepoužijí. Ukončete ho pomocí stop-designer.bat --port"
  set "M_CHROME=Chrome nebyl nalezen, otevírám výchozí prohlížeč."
  set "M_PORT=Zvolený port používá jiná služba."
) else (
  set "M_NODE=Node.js was not found. Install Node.js 20 or newer."
  set "M_START=Starting the Designer server on port"
  set "M_FAILED=The server did not start. See its window on the taskbar."
  set "M_RUNNING=The server is already running; the other options are ignored. Stop it with stop-designer.bat --port"
  set "M_CHROME=Chrome was not found, opening the default browser."
  set "M_PORT=Another service uses the chosen port."
)
where node >nul 2>nul || (echo %M_NODE% & exit /b 1)
set "PORT="
for /f "delims=" %%P in ('node launch-port.mjs %*') do set "PORT=%%P"
if not defined PORT exit /b 1
set "URL=http://127.0.0.1:%PORT%/designer/"

powershell -NoProfile -Command "if (Get-NetTCPConnection -LocalPort %PORT% -State Listen -ErrorAction SilentlyContinue) { exit 0 } else { exit 1 }"
if errorlevel 1 (
  echo %M_START% %PORT%...
  start "Takt Web Designer – server" /min node "%~dp0server.mjs" --no-window %*
  powershell -NoProfile -Command "for ($i = 0; $i -lt 50; $i++) { try { $r = Invoke-WebRequest -UseBasicParsing ([Uri]::new([Uri]$env:URL, '/api/state')) -TimeoutSec 1; if ($r.Headers['X-Takt-Web-Designer'] -eq '1') { exit 0 } } catch { Start-Sleep -Milliseconds 300 } }; exit 1"
  if errorlevel 1 (echo %M_FAILED% & pause & exit /b 1)
) else (
  powershell -NoProfile -Command "try { $r = Invoke-WebRequest -UseBasicParsing ([Uri]::new([Uri]$env:URL, '/api/state')) -TimeoutSec 2; if ($r.Headers['X-Takt-Web-Designer'] -eq '1') { exit 0 } } catch {}; exit 1"
  if errorlevel 1 goto occupied
  if not "%~1"=="" echo %M_RUNNING% %PORT%.
)

set "CHROME="
for %%P in ("%ProgramFiles%\Google\Chrome\Application\chrome.exe" "%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe" "%LocalAppData%\Google\Chrome\Application\chrome.exe") do (
  if not defined CHROME if exist %%P set "CHROME=%%~P"
)
if defined CHROME (
  start "" "%CHROME%" --app=%URL% --window-size=1600,1000
) else (
  echo %M_CHROME%
  start "" "%URL%"
)
exit /b 0

:occupied
echo %M_PORT%
exit /b 1
