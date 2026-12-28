@echo off
setlocal
pushd "%~dp0" || exit /b 1
node scripts\clean.mjs %*
set "cleanExit=%errorlevel%"
popd
exit /b %cleanExit%
