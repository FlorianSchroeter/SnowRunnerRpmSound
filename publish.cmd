@echo off
rem Builds the framework-dependent test package: dist\SnowRunnerRpmSound.zip (exe, pointers, truck defaults, readme).
cd /d "%~dp0"
if exist dist\SnowRunnerRpmSound rmdir /s /q dist\SnowRunnerRpmSound
dotnet publish app\SnowRunnerRpmSound.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist\SnowRunnerRpmSound || goto :error
del /q dist\SnowRunnerRpmSound\*.pdb 2>nul
copy /y app\README-package.txt dist\SnowRunnerRpmSound\README.txt >nul
if exist dist\SnowRunnerRpmSound.zip del dist\SnowRunnerRpmSound.zip
rem Bypass only for this call: Compress-Archive is a script module, which the default "Restricted" policy refuses to load.
powershell -NoProfile -ExecutionPolicy Bypass -Command "Compress-Archive -Path 'dist\SnowRunnerRpmSound\*' -DestinationPath 'dist\SnowRunnerRpmSound.zip'" || goto :error
if not exist dist\SnowRunnerRpmSound.zip goto :error
echo.
echo Package: %~dp0dist\SnowRunnerRpmSound.zip
pause
exit /b 0
:error
echo Packaging failed, see the messages above.
pause
exit /b 1
