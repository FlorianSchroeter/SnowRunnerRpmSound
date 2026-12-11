@echo off
rem Builds the release package in dist\: SnowRunnerRpmSound.zip (exe, pointers, truck defaults, readme), its .sha256 and game_version.txt.
rem Upload all three to a GitHub release tagged v<Version from app\SnowRunnerRpmSound.csproj>; the app's update check reads them.
cd /d "%~dp0"
if exist dist\SnowRunnerRpmSound rmdir /s /q dist\SnowRunnerRpmSound
dotnet publish app\SnowRunnerRpmSound.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist\SnowRunnerRpmSound || goto :error
del /q dist\SnowRunnerRpmSound\*.pdb 2>nul
copy /y app\README-package.txt dist\SnowRunnerRpmSound\README.txt >nul
if exist dist\SnowRunnerRpmSound.zip del dist\SnowRunnerRpmSound.zip
if exist dist\SnowRunnerRpmSound.zip.sha256 del dist\SnowRunnerRpmSound.zip.sha256
rem Bypass only for this call: Compress-Archive is a script module, which the default "Restricted" policy refuses to load.
powershell -NoProfile -ExecutionPolicy Bypass -Command "Compress-Archive -Path 'dist\SnowRunnerRpmSound\*' -DestinationPath 'dist\SnowRunnerRpmSound.zip'" || goto :error
if not exist dist\SnowRunnerRpmSound.zip goto :error
rem Get-FileHash is a script function as well, hence the same bypass.
powershell -NoProfile -ExecutionPolicy Bypass -Command "(Get-FileHash 'dist\SnowRunnerRpmSound.zip' -Algorithm SHA256).Hash + '  SnowRunnerRpmSound.zip' | Set-Content -Encoding ascii 'dist\SnowRunnerRpmSound.zip.sha256'" || goto :error
copy /y pointers\game_version.txt dist\game_version.txt >nul || goto :error
echo.
echo Release files in %~dp0dist:
echo   SnowRunnerRpmSound.zip, SnowRunnerRpmSound.zip.sha256, game_version.txt
pause
exit /b 0
:error
echo Packaging failed, see the messages above.
pause
exit /b 1
