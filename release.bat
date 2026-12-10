@echo off
rem Builds the files to attach to a public release, into release\
rem   Burrow-win-x64.zip            PC, offline edition    - one Burrow.exe, .NET included (nothing to install)
rem   Burrow-WifiSync-win-x64.zip   PC, Wi-Fi sync edition - same, with phone sync over home Wi-Fi
rem   release.bat android           also builds Burrow.apk and Burrow-WifiSync.apk (needs the Android tools;
rem                                 sign them with your own key - see make-signing-key.bat)
rem The first run downloads the .NET runtime packs from nuget.org (allowed by nuget.config); the apps never go online.
setlocal
cd /d "%~dp0"
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1
if exist release rmdir /s /q release
mkdir release

call :pc Burrow "" || goto :fail
call :pc Burrow-WifiSync "-p:WifiSync=true" || goto :fail

if /i "%~1"=="android" (
  call build-android.bat || goto :fail
  call build-android.bat wifi || goto :fail
  copy /y publish\android\Burrow.apk release\ >nul
  copy /y publish\android\Burrow-WifiSync.apk release\ >nul
)

pushd release
powershell -NoProfile -Command "Get-ChildItem -File | Get-FileHash -Algorithm SHA256 | ForEach-Object { '{0}  {1}' -f $_.Hash.ToLower(), (Split-Path $_.Path -Leaf) } | Set-Content -Encoding ascii SHA256SUMS.txt"
popd
echo.
echo Release files are in %~dp0release\
dir /b release
goto :eof

:pc
set NAME=%~1
dotnet publish src\OfflineBudget\OfflineBudget.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none %~2 -o release\%NAME% || exit /b 1
powershell -NoProfile -Command "Compress-Archive -Path 'release\%NAME%\*' -DestinationPath 'release\%NAME%-win-x64.zip' -Force" || exit /b 1
rmdir /s /q release\%NAME%
exit /b 0

:fail
echo Release build failed.
exit /b 1
