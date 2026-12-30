@echo off
setlocal
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /win32icon:ExplorerTabs.ico /out:ExplorerTabs.exe /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.CSharp.dll ExplorerTabs.cs AssemblyInfo.cs
if errorlevel 1 exit /b 1
echo Built ExplorerTabs.exe
