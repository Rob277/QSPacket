@echo off
REM ---------------------------------------------------------------------------
REM  QSPacket build script (Windows)
REM
REM  QSPacket targets .NET 10 (LTS). A machine may also have an older SDK
REM  installed, and Windows resolves PATH machine-first, so plain `dotnet` can
REM  pick the wrong one. This script locates a .NET 10 SDK deliberately.
REM
REM  Usage:  build.cmd [Debug|Release] [extra dotnet arguments...]
REM
REM  Arguments after the configuration go to the publish commands. A checkout
REM  without models/ publishes without the assistant's weights, which is the
REM  normal case: Setup - Models downloads a model on request.
REM ---------------------------------------------------------------------------
setlocal

set CONFIG=%~1
if "%CONFIG%"=="" set CONFIG=Release

set DOTNET_EXE=

REM 1. A user-local install takes precedence, so a developer can build without
REM    an administrator install.
if exist "%USERPROFILE%\.dotnet\dotnet.exe" (
    for /f "tokens=*" %%v in ('"%USERPROFILE%\.dotnet\dotnet.exe" --version 2^>nul') do (
        echo %%v | findstr /b "10." >nul && set DOTNET_EXE=%USERPROFILE%\.dotnet\dotnet.exe
    )
)

REM 2. Fall back to the machine-wide install if it is a .NET 10 SDK.
if "%DOTNET_EXE%"=="" (
    if exist "%ProgramFiles%\dotnet\dotnet.exe" (
        for /f "tokens=*" %%v in ('"%ProgramFiles%\dotnet\dotnet.exe" --version 2^>nul') do (
            echo %%v | findstr /b "10." >nul && set DOTNET_EXE=%ProgramFiles%\dotnet\dotnet.exe
        )
    )
)

REM 3. Last resort: whatever is on PATH.
if "%DOTNET_EXE%"=="" set DOTNET_EXE=dotnet

echo Using SDK: %DOTNET_EXE%
"%DOTNET_EXE%" --version

set SLN=%~dp0QSPacket.sln

echo.
echo === restore ===
"%DOTNET_EXE%" restore "%SLN%" || exit /b 1

echo.
echo === build (%CONFIG%) ===
"%DOTNET_EXE%" build "%SLN%" -c %CONFIG% --no-restore || exit /b 1

echo.
echo === test (%CONFIG%) ===
"%DOTNET_EXE%" test "%SLN%" -c %CONFIG% --no-build --nologo || exit /b 1

echo.
echo === publish (%CONFIG%) ===
set SLN_DIR=%~dp0

REM Arguments after the configuration go to the publish commands. They are
REM taken from %* with tokens=1,*: `shift` would not help, because it does
REM not change %*, and the configuration is the first argument.
set "EXTRA="
for /f "tokens=1,* delims= " %%a in ("%*") do set "EXTRA=%%b"
for %%r in (win-x64 linux-x64 linux-arm64) do (
    echo.
echo   -- %%r
    "%DOTNET_EXE%" publish "%SLN_DIR%src\QSPacket.App\QSPacket.App.csproj" -c %CONFIG% -o "%SLN_DIR%out\%%r" -r %%r --self-contained true %EXTRA% || exit /b 1
)

echo.
echo Build complete.
endlocal
