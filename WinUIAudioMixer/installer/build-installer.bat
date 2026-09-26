@echo off
setlocal

set ISCC="C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
set PROJECT=..\WinUIAudioMixer\WinUIAudioMixer.csproj

echo [1/3] Cleaning previous build output...
rem A stale obj/bin from a prior publish (e.g. self-contained) can make dotnet skip
rem regenerating the apphost, leaving it with a mismatched self-contained marker that
rem breaks the shipped exe. Always start from a clean tree.
if exist "..\WinUIAudioMixer\bin" rmdir /s /q "..\WinUIAudioMixer\bin"
if exist "..\WinUIAudioMixer\obj" rmdir /s /q "..\WinUIAudioMixer\obj"

echo.
echo [2/3] Publishing Release build...
dotnet publish "%PROJECT%" -c Release -r win-x64 --self-contained false -o "..\WinUIAudioMixer\bin\Release\net8.0-windows10.0.22621.0\win-x64\publish"
if errorlevel 1 (
    echo ERROR: dotnet publish failed.
    pause
    exit /b 1
)

echo.
echo [3/3] Building installer...
%ISCC% setup.iss
if errorlevel 1 (
    echo ERROR: Inno Setup compile failed.
    pause
    exit /b 1
)

echo.
echo Done! Installer is in installer\output\
start "" "output"
