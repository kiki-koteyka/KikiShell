@echo off
setlocal
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul 2>&1
if errorlevel 1 (echo vcvars64 failed & exit /b 1)

set SDK=C:\Program Files (x86)\Windows Kits\10
set SDKV=10.0.26100.0
set VCPKG=%~dp0vcpkg_installed\x64-windows
set OUT=%~dp0out
if not exist "%OUT%" mkdir "%OUT%"

set CFLAGS=/nologo /std:c++20 /EHsc /W3 /DUNICODE /D_UNICODE /DWIN32_LEAN_AND_MEAN /DNOMINMAX
set INCLUDES=/I"%SDK%\Include\%SDKV%\um" /I"%SDK%\Include\%SDKV%\shared" /I"%SDK%\Include\%SDKV%\cppwinrt" /I"%VCPKG%\include"
set LIBS=/LIBPATH:"%SDK%\Lib\%SDKV%\um\x64" /LIBPATH:"%SDK%\Lib\%SDKV%\ucrt\x64" /LIBPATH:"%VCPKG%\lib"

echo [1/1] KikiTbInject.exe
cl %CFLAGS% %INCLUDES% injector.cpp /Fo"%OUT%\injector2.obj" /Fe"%OUT%\KikiTbInject2.exe" /link /MACHINE:X64 %LIBS% detours.lib user32.lib advapi32.lib
if errorlevel 1 exit /b 1

echo OK
