@echo off
rem Build TaktBridge.dll (x86, Release, static CRT /MT, Win32/COM only).
rem   out\Release\TaktBridge.dll        product build
rem   out\EmptyHashList\TaktBridge.dll  test variant with an empty built-in hash list (acceptance criterion 1.8)
rem Mosaic.exe is needed as a data file: MB_MOSAIC_EXE, by default the installed Mosaic 2026.1. It is not started. The
rem compiler reads the COM interfaces from its type library (src\mosaic_api.h) and the menu test its resources.
rem Before the DLL the unit tests of the pure simulator logic are built and run (tests\sim_logic_tests.cpp).
rem "build.cmd tests" runs only them, without Mosaic (the menu is then not compared with Mosaic.exe).
setlocal
set VCVARS=C:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvarsall.bat
if not exist "%VCVARS%" set VCVARS=C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvarsall.bat
call "%VCVARS%" x86 >nul 2>nul || (echo vcvarsall x86 failed & exit /b 1)
cd /d "%~dp0"
if not exist out\obj mkdir out\obj
if /i "%~1"=="tests" set "MB_MOSAIC_EXE=" & call :tests & exit /b
call :mosaic || exit /b 1
midl /nologo /win32 /tlb out\obj\TaktBridge.tlb /h out\obj\TaktBridge_h.h /iid out\obj\TaktBridge_i.c src\TaktBridge.idl || exit /b 1
call :tests || exit /b 1
call :variant Release "" || exit /b 1
call :variant EmptyHashList "/DMB_EMPTY_HASHLIST" || exit /b 1
echo BUILD OK
exit /b 0

:mosaic
if not defined MB_MOSAIC_EXE set "MB_MOSAIC_EXE=C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\Mosaic.exe"
if not exist "%MB_MOSAIC_EXE%" goto :nomosaic
for %%F in ("%MB_MOSAIC_EXE%") do set "MOSAIC_DIR=%%~dpF." & set "MOSAIC_NAME=%%~nxF"
if /i not "%MOSAIC_NAME%"=="Mosaic.exe" goto :nomosaic
rem Another version could have other interfaces: only a Mosaic.exe from the built-in list of TaktBridge.cpp is accepted.
set MOSAIC_SHA=
for /f %%H in ('certutil -hashfile "%MB_MOSAIC_EXE%" SHA256 ^| findstr /r /x "[0-9a-f][0-9a-f]*"') do set MOSAIC_SHA=%%H
if not defined MOSAIC_SHA echo The SHA-256 of "%MB_MOSAIC_EXE%" cannot be computed. & exit /b 1
findstr /c:"\"%MOSAIC_SHA%\"" src\TaktBridge.cpp >nul || (echo Unknown version of Mosaic.exe, SHA-256 %MOSAIC_SHA%. Check the interfaces and add it to kBuiltinMosaicSha256. & exit /b 1)
exit /b 0
:nomosaic
echo Mosaic.exe was not found: "%MB_MOSAIC_EXE%". Install Mosaic 2026.1 or set MB_MOSAIC_EXE to the path of its Mosaic.exe.
exit /b 1

:tests
if not exist out\tests mkdir out\tests
cl /nologo /utf-8 /EHsc /O1 /W4 /wd4100 /MT /Foout\tests\ /Feout\tests\sim_logic_tests.exe tests\sim_logic_tests.cpp /link user32.lib || exit /b 1
if not defined MB_MOSAIC_EXE out\tests\sim_logic_tests.exe tests\data\menu-2026.1.txt & exit /b
out\tests\sim_logic_tests.exe tests\data\menu-2026.1.txt "%MB_MOSAIC_EXE%" || exit /b 1
exit /b 0

:variant
if not exist out\%1 mkdir out\%1
if not exist out\obj\%1 mkdir out\obj\%1
rc /nologo %~2 /fo out\obj\%1\TaktBridge.res src\TaktBridge.rc || exit /b 1
cl /nologo /utf-8 /EHsc /O2 /GL /W4 /wd4100 /MT /LD /DNDEBUG %~2 /I "%MOSAIC_DIR%" /Foout\obj\%1\ /Fdout\obj\%1\ /Feout\%1\TaktBridge.dll src\TaktBridge.cpp out\obj\%1\TaktBridge.res /link /LTCG /DEF:src\TaktBridge.def ole32.lib oleaut32.lib user32.lib advapi32.lib bcrypt.lib rpcrt4.lib shell32.lib version.lib iphlpapi.lib ws2_32.lib gdi32.lib || exit /b 1
exit /b 0
