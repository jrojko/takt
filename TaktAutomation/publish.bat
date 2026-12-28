@echo off
setlocal
if not "%~2"=="" goto usage
if not "%~1"=="" if /I not "%~1"=="-IncludeBridge" goto usage

pushd "%~dp0" || exit /b 1
if not exist "..\TaktBridge\out\Release\TaktBridge.dll" (
    echo TaktBridge.dll was not built. Run TaktBridge\build.cmd first. 1>&2
    popd
    exit /b 1
)

dotnet publish "src\TaktAutomation\TaktAutomation.csproj" -c Release -o "out\publish"
if not "%errorlevel%"=="0" goto done

copy /y /b "..\TaktBridge\out\Release\TaktBridge.dll" "out\publish\TaktBridge.dll" >nul
if errorlevel 1 goto done
echo Copied TaktBridge.dll to out\publish.

"out\publish\TaktAutomation.exe" --version

:done
set "publishExit=%errorlevel%"
popd
exit /b %publishExit%

:usage
echo Usage: publish.bat [-IncludeBridge] 1>&2
exit /b 2
