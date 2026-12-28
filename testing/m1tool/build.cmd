@echo off
rem Build m1tool.exe (x86, test hook of the TaktAutomation tests)
setlocal
set VCVARS=C:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvarsall.bat
if not exist "%VCVARS%" set VCVARS=C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvarsall.bat
call "%VCVARS%" x86 >nul 2>nul || (echo vcvarsall x86 failed & exit /b 1)
cd /d "%~dp0" || exit /b 1
if not exist out mkdir out
cl /nologo /O2 /W3 /MT /Foout\ /Feout\m1tool.exe m1tool.cpp || exit /b 1
echo BUILD OK
exit /b 0
