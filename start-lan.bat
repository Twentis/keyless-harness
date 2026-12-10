@echo off
rem Same as start.bat, plus access to the web UI from devices on the same Wi-Fi (--lan)
chcp 65001 >nul
dotnet run --project "%~dp0src\KeylessHarness" -- --lan %*
pause
