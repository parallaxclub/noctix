@echo off
chcp 65001 >nul
cd /d "%~dp0"

echo.
echo [1/2] Собираю NOCTIX (со встроенным .NET, чтобы работал на любом ПК)...
if exist dist rmdir /s /q dist
dotnet publish NOCTIX.csproj -c Release -r win-x64 --self-contained true -o dist
if errorlevel 1 goto fail

call :findiscc
if defined ISCC goto compile

echo.
echo Inno Setup 6 не найден. Пробую установить через winget...
winget install -e --id JRSoftware.InnoSetup --accept-package-agreements --accept-source-agreements
call :findiscc
if defined ISCC goto compile

echo.
echo Не получилось найти Inno Setup. Скачай и установи его отсюда:
echo https://jrsoftware.org/isdl.php
echo Потом снова запусти make-installer.bat
pause
exit /b 1

:compile
echo.
echo [2/2] Собираю установщик...
"%ISCC%" installer.iss
if errorlevel 1 goto fail
echo.
echo Готово! Установщик лежит в папке installer
explorer "%~dp0installer"
exit /b 0

:findiscc
set "ISCC="
if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if exist "%LocalAppData%\Programs\Inno Setup 6\ISCC.exe" set "ISCC=%LocalAppData%\Programs\Inno Setup 6\ISCC.exe"
exit /b 0

:fail
echo.
echo Что-то пошло не так. Скинь текст выше в чат.
pause
exit /b 1
