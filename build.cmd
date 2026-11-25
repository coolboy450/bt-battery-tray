@echo off
rem Builds BtBatteryTray.exe with the C# compiler that comes with Windows. No SDK, no installs.
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist bin mkdir bin
"%CSC%" /nologo /target:winexe /codepage:65001 /optimize+ /out:bin\BtBatteryTray.exe /reference:System.Windows.Forms.dll /reference:System.Drawing.dll src\BatteryTray.cs
if errorlevel 1 (echo Build failed & exit /b 1)
echo Built bin\BtBatteryTray.exe
