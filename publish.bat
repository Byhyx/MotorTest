@echo off
setlocal
cd /d "%~dp0"
if /i "%~1"=="--inner" (set "NO_PAUSE=1") else (set "NO_PAUSE=")

set "NUGET_SOURCE=https://api.nuget.org/v3/index.json"
set "NUGET_CONFIG=NuGet.config"
set "RUNTIME=win-x64"
set "OUTPUT_DIR=publish"
set "DOTNET_CLI_HOME=%cd%\.dotnet_home"
if not exist "%DOTNET_CLI_HOME%" mkdir "%DOTNET_CLI_HOME%"

echo ========================================
echo Build and publish MotorTester
echo ========================================
echo.

echo [1/4] Clean old publish directory...
if exist "%OUTPUT_DIR%" rd /s /q "%OUTPUT_DIR%"

echo [2/4] Restore packages with fixed source...
dotnet restore MotorTester.slnx --configfile "%NUGET_CONFIG%" --source "%NUGET_SOURCE%" --ignore-failed-sources -v minimal
if errorlevel 1 goto :fail

echo [3/4] Publish single-file executable...
dotnet publish src/MotorTester.Wpf -c Release -r %RUNTIME% --self-contained -p:PublishSingleFile=true -o "%OUTPUT_DIR%" --no-restore --configfile "%NUGET_CONFIG%"
if errorlevel 1 goto :fail

echo [4/4] Done.
echo Output: %cd%\%OUTPUT_DIR%
echo Exe: %OUTPUT_DIR%\MotorTester.Wpf.exe
echo.
if defined NO_PAUSE exit /b 0
pause
exit /b 0

:fail
echo.
echo Publish failed. Check logs above.
if defined NO_PAUSE exit /b 1
pause
exit /b 1
