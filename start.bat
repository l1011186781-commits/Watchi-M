@echo off
if not exist "%~dp0build\Watchi M.exe" (
    call "%~dp0build.bat"
    if errorlevel 1 exit /b 1
)
start "" "%~dp0build\Watchi M.exe"
