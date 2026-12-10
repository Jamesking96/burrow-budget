@echo off
rem Builds Burrow (Release). The first build downloads one Microsoft package (Windows API definitions for OCR); nothing else.
setlocal
cd /d "%~dp0"
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1
dotnet build OfflineBudget.sln -c Release || goto :fail
echo.
echo Built: src\OfflineBudget\bin\Release\net8.0-windows10.0.19041.0\Burrow.exe
goto :eof
:fail
echo Build failed.
exit /b 1
