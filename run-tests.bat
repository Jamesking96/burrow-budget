@echo off
rem Runs the core logic tests (encryption, budget maths, CSV parsing).
cd /d "%~dp0"
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1
dotnet run --project tests\OfflineBudget.Tests -c Release
