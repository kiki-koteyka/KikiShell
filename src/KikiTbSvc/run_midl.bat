@echo off
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvarsall.bat" x64
cd /d "C:\KikiShell\src\KikiTbSvc"
midl /nologo /Oicf /h KikiTbSvc.h /iid KikiTbSvc_i.c /proxy KikiTbSvc_p.c KikiTbSvc.idl
echo MIDL_EXIT=%ERRORLEVEL%