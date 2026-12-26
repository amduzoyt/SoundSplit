@echo off
rem Сборка AudioRouter штатным компилятором C#, который уже есть в Windows.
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

echo.
echo [1/2] Консольная утилита: audioroute.exe
"%CSC%" /nologo /target:exe /optimize+ /win32icon:app.ico /out:audioroute.exe audioroute.cs
if errorlevel 1 goto fail

echo [2/3] Панель в трее: audiorouter.exe
"%CSC%" /nologo /target:winexe /optimize+ ^
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll ^
    /win32icon:app.ico /resource:app.ico ^
    /out:audiorouter.exe audiorouter.cs
if errorlevel 1 goto fail

echo [3/3] Диагностическая версия: audiorouter-debug.exe
rem Та же программа, но с консолью: если что-то падает — увидите ошибку.
"%CSC%" /nologo /target:exe /optimize+ ^
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll ^
    /win32icon:app.ico /resource:app.ico ^
    /out:audiorouter-debug.exe audiorouter.cs
if errorlevel 1 goto fail

echo.
echo Готово:
echo   audioroute.exe            - консольная утилита
echo   audiorouter.exe           - панель с иконкой в трее
echo   audiorouter-debug.exe     - та же панель с консолью для поиска ошибок
exit /b 0

:fail
echo Сборка завершилась с ошибками.
exit /b 1
