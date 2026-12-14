@echo off
setlocal
cd /d "%~dp0..\..\build" || exit /b 1
set obj=ra3_overlay.dir\Release
cl /nologo /MD /O2 /Oy- /Gy /EHsc /utf-8 /std:c++17 /I..\third_party\minhook\include ..\tools\tests\highfps_test.cpp %obj%\hook.obj %obj%\buffer.obj %obj%\trampoline.obj %obj%\hde32.obj /link /OPT:REF /BASE:0x20000000 /DYNAMICBASE
if errorlevel 1 exit /b 1
call :run retail
if not "%errorlevel%"=="0" exit /b 1
call :run ep1
exit /b %errorlevel%
:run
rem Exit 77 means Windows placed another mapping at a required fixture address.
for /L %%i in (1,1,40) do (
  highfps_test.exe %1
  if not errorlevel 77 goto done
  if errorlevel 78 goto done
)
:done
exit /b %errorlevel%
