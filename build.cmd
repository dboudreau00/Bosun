@echo off
rem Builds Bosun.exe with the C# compiler that ships with Windows (no installs).
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
rem Windows Runtime metadata, for the clipboard history API (all in Windows, nothing to install).
set NETFX=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set WINRT=/r:%WINDIR%\System32\WinMetadata\Windows.ApplicationModel.winmd /r:%WINDIR%\System32\WinMetadata\Windows.Foundation.winmd /r:%NETFX%\System.Runtime.dll /r:%NETFX%\System.Runtime.WindowsRuntime.dll
if not exist obj mkdir obj

"%CSC%" /nologo /out:obj\MakeIcon.exe /r:System.Drawing.dll src\MakeIcon.cs src\Logo.cs || exit /b 1
obj\MakeIcon.exe obj\bosun.ico obj\bosun.png || exit /b 1
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /win32icon:obj\bosun.ico /out:Bosun.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll /r:System.Core.dll /r:System.Xml.dll /r:Microsoft.CSharp.dll /r:System.Web.Extensions.dll %WINRT% src\Version.cs src\Bosun.cs src\Shell.cs src\Display.cs src\Hygiene.cs src\Elevation.cs src\Rigging.cs src\Anchors.cs src\Logbook.cs src\Startup.cs src\Glance.cs src\Hull.cs src\Schedule.cs src\Folders.cs src\DeepScan.cs src\ClaudeCode.cs src\EventLogs.cs src\Found.cs src\Plans.cs src\Logo.cs || exit /b 1
echo Built Bosun.exe

rem The installer carries Bosun.exe and the license inside it.
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /win32icon:obj\bosun.ico /out:BosunSetup.exe /resource:Bosun.exe,Bosun.exe /resource:LICENSE,LICENSE.txt /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll /r:Microsoft.CSharp.dll /r:System.Web.Extensions.dll src\Version.cs src\Setup.cs src\Logo.cs || exit /b 1
echo Built BosunSetup.exe
