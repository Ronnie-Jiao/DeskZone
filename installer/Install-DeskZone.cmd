@echo off
for /f "tokens=2 delims=:" %%A in ('chcp') do set "DeskZonePreviousCodePage=%%A"
chcp 65001 >nul
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File "%~dp0Start-DeskZoneInstaller.ps1" %*
set "DeskZoneInstallerExit=%ERRORLEVEL%"
if not "%DeskZoneInstallerExit%"=="0" (
    echo 桌序 DeskZone 安装程序未能启动。
    echo 详细信息："%LOCALAPPDATA%\DeskZone\logs\installer-*.log"
    set /p "DeskZoneClose=按回车键关闭此窗口："
)
chcp %DeskZonePreviousCodePage% >nul
exit /b %DeskZoneInstallerExit%
