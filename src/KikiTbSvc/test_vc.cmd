@echo off
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
echo VCVARS_EXIT=%ERRORLEVEL% > C:\KikiShell\v.txt
cd /d C:\KikiShell\src\KikiTbSvc
echo CD_DONE >> C:\KikiShell\v.txt
