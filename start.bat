@echo off
chcp 65001 >nul
dotnet run --project "%~dp0src\KeylessHarness" -- %*
pause
