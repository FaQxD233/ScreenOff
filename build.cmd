@echo off
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /out:"%~dp0ScreenOff.exe" /r:System.Management.dll /win32icon:"%~dp0ScreenOff.ico" /resource:"%~dp0ScreenOff.ico",ScreenOff.ico "%~dp0ScreenOff.cs"
if errorlevel 1 (
    echo Build failed.
    pause
    exit /b 1
)
echo Built ScreenOff.exe
