@echo off
rem Same as start.bat, plus access to the web UI from devices on the same Wi-Fi (--lan)
chcp 65001 >nul
set "DOTNET=dotnet"
if exist "%LOCALAPPDATA%\Microsoft\dotnet-keyless\dotnet.exe" set "DOTNET=%LOCALAPPDATA%\Microsoft\dotnet-keyless\dotnet.exe"
"%DOTNET%" run --project "%~dp0src\KeylessHarness" -- --lan %*
pause
