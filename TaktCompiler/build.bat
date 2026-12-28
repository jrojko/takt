@echo off
setlocal
pushd "%~dp0" || exit /b 1

dotnet build "src\Takt.Cli\Takt.Cli.csproj" --configuration Release
set "buildExit=%errorlevel%"
popd
exit /b %buildExit%
