@echo off
setlocal
chcp 65001 >nul

for %%I in ("%~dp0.") do set "RELEASE_ROOT=%%~fI"
set "RUNTIME_ROOT=%RELEASE_ROOT%\runtime"
set "APP_ROOT=%RUNTIME_ROOT%\_app\Mirrly"
set "EXE=%APP_ROOT%\Mirrly.exe"
set "WEBVIEW2_USER_DATA_FOLDER=%RUNTIME_ROOT%\_support\webview2-user-data"

if not exist "%EXE%" (
    echo Mirrly executable was not found:
    echo %EXE%
    echo.
    echo Do not move this launcher away from the runtime folder.
    pause
    exit /b 1
)

if not exist "%WEBVIEW2_USER_DATA_FOLDER%" mkdir "%WEBVIEW2_USER_DATA_FOLDER%" >nul 2>nul

start "" /D "%APP_ROOT%" "%EXE%"
exit /b 0
