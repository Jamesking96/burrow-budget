@echo off
rem Builds a ready-to-run copy of Burrow (Burrow.exe + its DLLs).
rem   publish.bat        -> publish\        OFFLINE edition (no networking code at all)  [default]
rem   publish.bat wifi   -> publish-wifi\   Wi-Fi sync edition (can sync with your phone on your home Wi-Fi)
rem The first build downloads one Microsoft package (Windows API definitions, for receipt OCR). The app itself never goes online.
setlocal
cd /d "%~dp0"
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1
set OUT=publish
set EXTRA=
if /i "%~1"=="wifi" (set OUT=publish-wifi& set EXTRA=-p:WifiSync=true)
if exist %OUT% rmdir /s /q %OUT%
dotnet build src\OfflineBudget\OfflineBudget.csproj -c Release -o %OUT% -p:DebugType=none %EXTRA% || goto :fail
echo.
echo Ready: %~dp0%OUT%\Burrow.exe
echo (Keep the whole %OUT% folder together; you can move or copy it anywhere.)
goto :eof
:fail
echo Publish failed.
exit /b 1
