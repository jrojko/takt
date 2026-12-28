@echo off
setlocal
pushd "%~dp0" || exit /b 1

where npm.cmd >nul 2>nul || (
    echo Node.js and npm are required. See README.md. 1>&2
    popd
    exit /b 1
)

call npm.cmd ci --no-audit --no-fund
set "installExit=%errorlevel%"
popd
exit /b %installExit%
