@echo off
cd /d "%~dp0"
dotnet "Engine\Geewiz.Editor.dll" --player "Game"
if errorlevel 1 pause
