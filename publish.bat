@echo off
chcp 65001 >nul
echo ========================================
echo 开始打包发布 MotorTester
echo ========================================
echo.

echo [1/3] 清理旧的发布文件...
if exist "publish" rd /s /q "publish"

echo [2/3] 发布单文件版本...
dotnet publish src/MotorTester.Wpf -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish

echo [3/3] 完成！
echo.
echo 发布文件位置: %cd%\publish
echo 可执行文件: publish\MotorTester.Wpf.exe
echo.
pause
