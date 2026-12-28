@echo off
setlocal
set "TAKT_DOCS_PUBLIC="
set "task="
set "target=%~1"
if not defined target set "target=local"
if not "%~3"=="" goto usage
set "fromExplorer="
if "%~2"=="--from-explorer" set "fromExplorer=-FromExplorer"
if not "%~2"=="" if not defined fromExplorer goto usage
if /i "%target%"=="public" set "task=build:public"
if /i "%target%"=="local" set "task=build"
if not defined task goto usage

rem Keep npm and Chromium at the Windows desktop user's normal privilege level.
set "TAKT_DOCS_LAUNCH_BATCH=%~f0"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "$ErrorActionPreference='Stop'; try { $p=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()); if (!$p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { exit 0 }; if ($env:fromExplorer) { throw 'Explorer is elevated too. Use a regular terminal.' }; $batch=$env:TAKT_DOCS_LAUNCH_BATCH; if ($batch.Contains([char]37)) { throw 'The build path must not contain a percent sign.' }; $h=0; $windows=(New-Object -ComObject Shell.Application).Windows(); $desktop=$windows.FindWindowSW(0,0,8,[ref]$h,1); if (!$desktop) { throw 'No Explorer desktop. Use a regular terminal.' }; $q=[string][char]34; $args='/d /v:off /s /c '+$q+$q+$batch+$q+' '+$env:target+' --from-explorer'+$q; $cmd=Join-Path ([Environment]::SystemDirectory) 'cmd.exe'; $desktop.Document.Application.ShellExecute($cmd,$args,(Split-Path -Parent $batch),'open',1); Write-Host 'Build opened in a regular Windows console.'; exit 10 } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }"
if "%errorlevel%"=="10" exit /b 0
if errorlevel 1 goto launchFailed

pushd "%~dp0" || goto launchFailed
where npm.cmd >nul 2>nul || (
    echo Node.js and npm are required. See README.md. 1>&2
    goto failed
)
if not exist "node_modules\.bin\astro.cmd" (
    call npm.cmd ci || goto failed
)
call npm.cmd run %task% || goto failed
if /i "%target%"=="public" set "TAKT_DOCS_PUBLIC=1"
node scripts\print-pdf.mjs || goto failed
popd
exit /b 0

:failed
popd
:launchFailed
if defined fromExplorer pause
exit /b 1

:usage
echo Usage: %~nx0 [public^|local] 1>&2
exit /b 2
