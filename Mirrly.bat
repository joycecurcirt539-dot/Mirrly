@echo off
setlocal
chcp 65001 >nul

for %%I in ("%~dp0.") do set "ROOT=%%~fI"
set "PROJECT=%ROOT%\_app\Mirrly\Mirrly.csproj"
set "EXE=%ROOT%\_app\Mirrly\bin\x64\Debug\net10.0-windows10.0.26100.0\win-x64\Mirrly.exe"

if /I "%~1"=="--rebuild" (
    taskkill /IM Mirrly.exe /F >nul 2>nul
    call :build
    goto :launch
)

powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$shell = New-Object -ComObject WScript.Shell; if ($shell.AppActivate('Mirrly')) { exit 0 } exit 1"
if "%ERRORLEVEL%"=="0" exit /b 0

if not exist "%EXE%" (
    call :build
)

goto :launch

:build
echo Building Mirrly...
dotnet build "%PROJECT%" -p:Platform=x64
if errorlevel 1 (
    echo.
    echo Mirrly build failed.
    pause
    exit /b 1
)
exit /b 0

:launch
if not exist "%EXE%" (
    echo.
    echo Mirrly executable was not found:
    echo %EXE%
    pause
    exit /b 1
)

start "" "%EXE%"
exit /b 0
