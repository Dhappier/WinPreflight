@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" exit /b 2
if not exist bin mkdir bin
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /out:bin\WinPreflight.exe WinPreflight.cs Comparison.cs || exit /b 1
if /i not "%~1"=="test" goto done
"%CSC%" /nologo /target:exe /main:Tests /platform:anycpu /codepage:65001 /out:bin\Tests.exe WinPreflight.cs Comparison.cs Tests.cs || exit /b 1
bin\Tests.exe || exit /b 1
:done
popd
exit /b 0
