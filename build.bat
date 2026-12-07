@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo Собираю NOCTIX...
dotnet publish -c Release -r win-x64 --self-contained false -o publish
if errorlevel 1 (
  echo.
  echo Сборка не удалась. Скинь этот текст ошибки в чат.
  pause
  exit /b 1
)
start "" "publish\NOCTIX.exe"
