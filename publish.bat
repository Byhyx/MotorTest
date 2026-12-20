@echo off
setlocal
cd /d "%~dp0"
if /i "%~1"=="--inner" (set "NO_PAUSE=1") else (set "NO_PAUSE=")

set "NUGET_SOURCE=https://api.nuget.org/v3/index.json"
set "NUGET_CONFIG=NuGet.config"
set "RUNTIME=win-x64"
set "OUTPUT_DIR=publish"
set "APP_ASSET_DIR=src\MotorTester.Wpf"
set "MANUAL_CONVERTER=tools\md_to_html.py"
set "DOTNET_CLI_HOME=%cd%\.dotnet_home"
if not exist "%DOTNET_CLI_HOME%" mkdir "%DOTNET_CLI_HOME%"

echo ========================================
echo Build and publish MotorTester
echo ========================================
echo.

echo [1/7] Clean old publish directory...
if exist "%OUTPUT_DIR%" rd /s /q "%OUTPUT_DIR%"

echo [2/7] Generate user manual HTML from Markdown...
if not exist "%MANUAL_CONVERTER%" (
    echo [Error] Markdown converter not found: %MANUAL_CONVERTER%
    goto :fail
)
python "%MANUAL_CONVERTER%"
if errorlevel 1 goto :fail

echo [3/7] Restore packages with fixed source...
if exist "%NUGET_CONFIG%" (
    dotnet restore MotorTester.slnx --configfile "%NUGET_CONFIG%" --source "%NUGET_SOURCE%" --ignore-failed-sources -v minimal
) else (
    echo [Info] %NUGET_CONFIG% not found. Fallback to --source only.
    dotnet restore MotorTester.slnx --source "%NUGET_SOURCE%" --ignore-failed-sources -v minimal
)
if errorlevel 1 goto :fail

echo [4/7] Publish single-file executable...
dotnet publish src/MotorTester.Wpf/MotorTester.Wpf.csproj -c Release -r %RUNTIME% --self-contained -p:PublishSingleFile=true -o "%OUTPUT_DIR%" --no-restore
if errorlevel 1 goto :fail

echo [5/7] Copy runtime config files...
if not exist "%OUTPUT_DIR%\config" mkdir "%OUTPUT_DIR%\config"
if not exist "%OUTPUT_DIR%\data\mapping" mkdir "%OUTPUT_DIR%\data\mapping"
if not exist "%OUTPUT_DIR%\persist\nodes" mkdir "%OUTPUT_DIR%\persist\nodes"
call :copy_required "%APP_ASSET_DIR%\config\appsettings.yaml" "%OUTPUT_DIR%\config\appsettings.yaml"
if errorlevel 1 goto :fail
call :copy_required "%APP_ASSET_DIR%\config\AlarmCode.csv" "%OUTPUT_DIR%\config\AlarmCode.csv"
if errorlevel 1 goto :fail
call :copy_required "%APP_ASSET_DIR%\data\parameters.csv" "%OUTPUT_DIR%\data\parameters.csv"
if errorlevel 1 goto :fail
call :copy_required "%APP_ASSET_DIR%\data\pdo_mappable_objects.csv" "%OUTPUT_DIR%\data\pdo_mappable_objects.csv"
if errorlevel 1 goto :fail
call :copy_required "%APP_ASSET_DIR%\data\mapping\tpdo-mapping.json" "%OUTPUT_DIR%\data\mapping\tpdo-mapping.json"
if errorlevel 1 goto :fail

rem 兼容旧布局：将发布目录根下遗留文件移动到新目录（目标已存在则不覆盖）
call :move_if_missing "%OUTPUT_DIR%\appsettings.yaml" "%OUTPUT_DIR%\config\appsettings.yaml"
call :move_if_missing "%OUTPUT_DIR%\AlarmCode.csv" "%OUTPUT_DIR%\config\AlarmCode.csv"
call :move_if_missing "%OUTPUT_DIR%\parameters.csv" "%OUTPUT_DIR%\data\parameters.csv"
call :move_if_missing "%OUTPUT_DIR%\pdo_mappable_objects.csv" "%OUTPUT_DIR%\data\pdo_mappable_objects.csv"
call :move_if_missing "%OUTPUT_DIR%\tpdo-mapping.json" "%OUTPUT_DIR%\data\mapping\tpdo-mapping.json"
call :move_if_missing "%OUTPUT_DIR%\kilometer.csv" "%OUTPUT_DIR%\persist\kilometer.csv"
call :move_if_missing "%OUTPUT_DIR%\MotorParams" "%OUTPUT_DIR%\data\MotorParams"
call :move_if_missing "%OUTPUT_DIR%\DynamometerTables" "%OUTPUT_DIR%\data\DynamometerTables"
call :move_if_missing "%OUTPUT_DIR%\TestData" "%OUTPUT_DIR%\persist\TestData"
call :move_if_missing "%OUTPUT_DIR%\logs" "%OUTPUT_DIR%\persist\logs"
for %%F in ("%OUTPUT_DIR%\modbus_node_*.yaml" "%OUTPUT_DIR%\test_sequence_node_*.yaml") do (
    if exist "%%~fF" call :move_if_missing "%%~fF" "%OUTPUT_DIR%\persist\nodes\%%~nxF"
)

echo [6/7] Copy user manual HTML...
python "%MANUAL_CONVERTER%" --copy-to "%OUTPUT_DIR%"
if errorlevel 1 goto :fail

echo [7/7] Done.
echo Output: %cd%\%OUTPUT_DIR%
echo Exe: %OUTPUT_DIR%\MotorTester.wpf.exe
echo Manual: %OUTPUT_DIR%\*.html
echo.
if defined NO_PAUSE exit /b 0
pause
exit /b 0

:copy_required
if not exist "%~1" (
    echo [Error] Required file not found: %~1
    exit /b 1
)
copy /y "%~1" "%~2" >nul
if errorlevel 1 (
    echo [Error] Failed to copy file: %~1
    exit /b 1
)
exit /b 0

:move_if_missing
if not exist "%~1" exit /b 0
if exist "%~2" exit /b 0
for %%D in ("%~2") do if not exist "%%~dpD" mkdir "%%~dpD"
move /y "%~1" "%~2" >nul
exit /b 0

:fail
echo.
echo Publish failed. Check logs above.
if defined NO_PAUSE exit /b 1
pause
exit /b 1
