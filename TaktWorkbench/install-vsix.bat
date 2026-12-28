@echo off
setlocal EnableExtensions DisableDelayedExpansion
if not "%~2"=="" goto :usage
if not "%~1"=="" if /i not "%~1"=="--dry-run" goto :usage

pushd "%~dp0" || exit /b 1
set "result=1"

rem Read the version from package.json, so an old VSIX is never selected by accident.
call :findVsix takt-workbench vsix || goto :finish

set "codeCli="
for /f "delims=" %%I in ('where.exe code.cmd 2^>nul') do if not defined codeCli set "codeCli=%%I"
if not defined codeCli if exist "%LOCALAPPDATA%\Programs\Microsoft VS Code\bin\code.cmd" set "codeCli=%LOCALAPPDATA%\Programs\Microsoft VS Code\bin\code.cmd"
if not defined codeCli if exist "%ProgramFiles%\Microsoft VS Code\bin\code.cmd" set "codeCli=%ProgramFiles%\Microsoft VS Code\bin\code.cmd"
if not defined codeCli (
    echo ERROR: VS Code CLI code.cmd was not found. 1>&2
    goto :finish
)

echo VS Code: "%codeCli%"
echo Extension: "%vsix%"
if /i "%~1"=="--dry-run" (
    set "result=0"
    goto :finish
)

call "%codeCli%" --install-extension "%vsix%" --force
if errorlevel 1 goto :installFailed
echo Done. Reload any open VS Code windows.
set "result=0"
goto :finish

:findVsix
set "version="
for /f "delims=" %%V in ('powershell.exe -NoProfile -NonInteractive -Command "$ErrorActionPreference = 'Stop'; $p = ConvertFrom-Json -InputObject (Get-Content -Raw -LiteralPath 'package.json'); if ($p.name -ne '%~1' -or -not $p.version) { exit 1 }; $p.version"') do set "version=%%V"
if not defined version (
    echo ERROR: Cannot read the version from package.json. 1>&2
    exit /b 1
)
if not exist "%~1-%version%.vsix" (
    echo ERROR: Missing %CD%\%~1-%version%.vsix. Run npm run package first. 1>&2
    exit /b 1
)
set "%~2=%CD%\%~1-%version%.vsix"
exit /b 0

:installFailed
echo ERROR: VS Code reported an installation error. 1>&2

:finish
popd
exit /b %result%

:usage
echo Usage: %~nx0 [--dry-run] 1>&2
exit /b 2
