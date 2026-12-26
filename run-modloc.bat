@echo off
setlocal
cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 (
    echo [ModLoc] .NET 10 SDK was not found on your PATH.
    echo Download it from: https://dotnet.microsoft.com/download/dotnet/10.0
    echo See INSTALL.md for full installation instructions.
    pause
    exit /b 1
)

dotnet run --project "src\ModLoc.Cli\ModLoc.Cli.csproj" -c Release -- %*
set EXITCODE=%ERRORLEVEL%
if "%~1"=="" pause
exit /b %EXITCODE%
