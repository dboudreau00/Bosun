@echo off
rem Builds Bosun.exe with the C# compiler that ships with Windows (no installs).
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist obj mkdir obj

"%CSC%" /nologo /out:obj\MakeIcon.exe /r:System.Drawing.dll src\MakeIcon.cs src\Logo.cs || exit /b 1
obj\MakeIcon.exe obj\bosun.ico obj\bosun.png || exit /b 1
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /win32icon:obj\bosun.ico /out:Bosun.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll src\Bosun.cs src\Shell.cs src\Display.cs src\Hygiene.cs src\Elevation.cs src\Logo.cs || exit /b 1
echo Built Bosun.exe
