@echo off
setlocal
set "DOTNET_CMD=dotnet"
where dotnet >nul 2>nul
if errorlevel 1 (
    if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" (
        set "DOTNET_CMD=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe"
    ) else (
        echo [ERROR] .NET 8 SDK not found.
        exit /b 1
    )
)
"%DOTNET_CMD%" --list-sdks | findstr /B "8." >nul 2>nul
if errorlevel 1 (
    if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" (
        set "DOTNET_CMD=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe"
    ) else (
        echo [ERROR] .NET 8 SDK 8.x not found.
        exit /b 1
    )
)
echo Building Watchi M...
"%DOTNET_CMD%" publish "%~dp0WatchiM.csproj" -c Release -r win-x64 --no-self-contained -o "%~dp0build"
if errorlevel 1 (
    echo [ERROR] Build failed.
    exit /b 1
)
echo [OK] Built: %~dp0build\Watchi M.exe
exit /b 0
