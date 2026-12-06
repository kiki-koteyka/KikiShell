@echo off
setlocal
rem Сборка KikiTB: DLL (TAP + сервис) и инжектор. Запускать из src\KikiTbSvc.
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul 2>&1
if errorlevel 1 (echo vcvars64 failed & exit /b 1)

set SDK=C:\Program Files (x86)\Windows Kits\10
set SDKV=10.0.26100.0
set VCPKG=%~dp0vcpkg_installed\x64-windows
set OUT=%~dp0out
if not exist "%OUT%" mkdir "%OUT%"

set CFLAGS=/nologo /std:c++20 /EHsc /W3 /bigobj /DUNICODE /D_UNICODE /DWIN32_LEAN_AND_MEAN /DNOMINMAX /DRPCPROXY_ENABLE_CPP_NO_CINTERFACE /DENTRY_PREFIX=PSFactory_
set INCLUDES=/I"%SDK%\Include\%SDKV%\um" /I"%SDK%\Include\%SDKV%\shared" /I"%SDK%\Include\%SDKV%\cppwinrt" /I"%VCPKG%\include"
set LIBS=/LIBPATH:"%SDK%\Lib\%SDKV%\um\x64" /LIBPATH:"%SDK%\Lib\%SDKV%\ucrt\x64" /LIBPATH:"%VCPKG%\lib"

echo [1/2] KikiTbSvc29.dll
cl %CFLAGS% %INCLUDES% /LD dllmain.cpp tapsite.cpp visualtree.cpp service.cpp TaskbarAppearanceService.cpp XamlBlurBrush.cpp effects\CompositeEffect.cpp effects\FloodEffect.cpp effects\GaussianBlurEffect.cpp dock.cpp KikiTbSvc_i.c KikiTbSvc_p.c dlldata.c ^
 /Fo"%OUT%\\" /Fe"%OUT%\KikiTbSvc29.dll" ^
 /link /MACHINE:X64 /DEF:KikiTbSvc.def %LIBS% detours.lib windowsapp.lib ole32.lib oleaut32.lib user32.lib runtimeobject.lib advapi32.lib rpcrt4.lib d2d1.lib dxguid.lib
if errorlevel 1 exit /b 1

echo [2/2] KikiTbInject.exe
cl %CFLAGS% %INCLUDES% injector.cpp ^
 /Fo"%OUT%\\" /Fe"%OUT%\KikiTbInject.exe" ^
 /link /MACHINE:X64 %LIBS% detours.lib user32.lib advapi32.lib
if errorlevel 1 exit /b 1

if not exist "%~dp0..\..\artifacts\kikitb" mkdir "%~dp0..\..\artifacts\kikitb"
copy /y "%OUT%\KikiTbSvc29.dll" "%~dp0..\..\artifacts\kikitb\" >nul
copy /y "%OUT%\KikiTbInject.exe" "%~dp0..\..\artifacts\kikitb\" >nul
echo OK: artifacts\kikitb