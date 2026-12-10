@echo off
chcp 65001 >nul
rem An SDK installed by dotnet-install stays out of PATH: use it when it is there.
set "DOTNET=dotnet"
if exist "%LOCALAPPDATA%\Microsoft\dotnet-keyless\dotnet.exe" set "DOTNET=%LOCALAPPDATA%\Microsoft\dotnet-keyless\dotnet.exe"
"%DOTNET%" run --project "%~dp0src\KeylessHarness" -- %*
pause
