@echo off
rem Сборка SoundSplit штатным компилятором C#, который уже есть в Windows.
rem Visual Studio и .NET SDK не нужны.

setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe

if not exist "%CSC%" (
    echo Не найден csc.exe — проверьте, что установлен .NET Framework 4.x.
    exit /b 1
)

if not exist app.ico (
    echo Файл app.ico не найден в папке сборки — он нужен для иконок программы.
    exit /b 1
)
if not exist app_light.ico (
    echo Файл app_light.ico не найден в папке сборки — он нужен для светлой темы.
    exit /b 1
)

echo.
echo [1/2] Консольная утилита: audioroute.exe
"%CSC%" /nologo /target:exe /optimize+ /win32icon:app.ico /out:audioroute.exe audioroute.cs
if errorlevel 1 goto fail

echo [2/2] Панель в трее: SoundSplit.exe
"%CSC%" /nologo /target:winexe /optimize+ ^
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll ^
    /win32icon:app.ico /resource:app.ico /resource:app_light.ico ^
    /out:SoundSplit.exe audiorouter.cs
if errorlevel 1 goto fail

echo.
echo Готово:
echo   SoundSplit.exe           - панель с иконкой в трее (запускать её)
echo   audioroute.exe           - консольная утилита
exit /b 0

:fail
echo Сборка завершилась с ошибками.
exit /b 1
