@echo off
setlocal
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%FW%\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ /platform:x64 /win32icon:"%~dp0polki.ico" /out:"%~dp0..\Polki.exe" /lib:"%FW%\WPF" /r:PresentationCore.dll /r:PresentationFramework.dll /r:WindowsBase.dll /r:System.Xaml.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:Microsoft.VisualBasic.dll /r:Accessibility.dll /r:Microsoft.CSharp.dll "%~dp0Core.cs" "%~dp0ZoneWindow.cs" "%~dp0Find.cs" "%~dp0Search.cs" "%~dp0Undo.cs" "%~dp0Guard.cs" "%~dp0Desks.cs" "%~dp0Autostart.cs" "%~dp0WebMark.cs" "%~dp0Extras.cs" "%~dp0App.cs"
exit /b %ERRORLEVEL%
