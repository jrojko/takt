@echo off
setlocal
pushd "%~dp0" || exit /b 1

dotnet build "src\Takt.Cli\Takt.Cli.csproj" --configuration Debug
set "buildExit=%errorlevel%"
popd
exit /b %buildExit%
