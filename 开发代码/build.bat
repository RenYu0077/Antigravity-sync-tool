@echo off
set "FW=C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
for %%I in ("%~dp0..") do set "ROOT=%%~fI"
"%FW%\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 /win32icon:"%~dp0app.ico" /out:"%ROOT%\AntigravitySyncTool.exe" ^
    /r:System.dll ^
    /r:System.Core.dll ^
    /r:System.Drawing.dll ^
    /r:System.Xaml.dll ^
    /r:System.Windows.Forms.dll ^
    /r:"%FW%\WPF\WindowsBase.dll" ^
    /r:"%FW%\WPF\PresentationCore.dll" ^
    /r:"%FW%\WPF\PresentationFramework.dll" ^
    "%~dp0Program.cs"
if errorlevel 1 (
    echo Build FAILED!
    exit /b 1
)
echo Build SUCCEEDED: %ROOT%\AntigravitySyncTool.exe
