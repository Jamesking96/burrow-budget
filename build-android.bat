@echo off
rem Builds the Android app (Release) into publish\android\Burrow.apk
rem Needs: .NET 10 SDK with the "maui-android" workload, a JDK (Android Studio's is fine) and the Android SDK.
rem If android-signing\offlinebudget.keystore exists (see make-signing-key.bat) the APK is signed with it.
rem   build-android.bat        -> Burrow.apk                 OFFLINE edition (Android blocks all network use)  [default]
rem   build-android.bat wifi   -> Burrow-WifiSync.apk  Wi-Fi sync edition (talks to your PC on your home Wi-Fi)
setlocal
cd /d "%~dp0"
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1

if "%JAVA_HOME%"=="" if exist "C:\Program Files\Android\Android Studio\jbr\bin\java.exe" set "JAVA_HOME=C:\Program Files\Android\Android Studio\jbr"
if "%ANDROID_HOME%"=="" if exist "%LOCALAPPDATA%\Android\Sdk" set "ANDROID_HOME=%LOCALAPPDATA%\Android\Sdk"
if "%JAVA_HOME%"=="" (echo Could not find a JDK. Install Android Studio or set JAVA_HOME. & exit /b 1)
if "%ANDROID_HOME%"=="" (echo Could not find the Android SDK. Install Android Studio or set ANDROID_HOME. & exit /b 1)

set EDITION=
set EXTRA=
if /i "%~1"=="wifi" (set EDITION=-WifiSync& set EXTRA=-p:WifiSync=true)

set SIGNARGS=
if exist "android-signing\offlinebudget.keystore" (
  for /f "usebackq delims=" %%p in (`powershell -NoProfile -Command "$p = Read-Host 'Signing key password' -AsSecureString; [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($p))"`) do set "OB_KEY_PASS=%%p"
  set SIGNARGS=-p:ObKeystore="%~dp0android-signing\offlinebudget.keystore" -p:ObKeyAlias=offlinebudget -p:AndroidSigningStorePass=env:OB_KEY_PASS -p:AndroidSigningKeyPass=env:OB_KEY_PASS
) else (
  echo NOTE: No signing key found - using the .NET debug key. Fine for testing; run make-signing-key.bat before sharing.
)

dotnet publish src\OfflineBudget.Mobile\OfflineBudget.Mobile.csproj -f net10.0-android -c Release ^
  -p:JavaSdkDirectory="%JAVA_HOME%" -p:AndroidSdkDirectory="%ANDROID_HOME%" %SIGNARGS% %EXTRA% -o publish\android-build || goto :fail
set OB_KEY_PASS=

if not exist publish\android mkdir publish\android
for %%f in (publish\android-build\*-Signed.apk) do copy /y "%%f" publish\android\Burrow%EDITION%.apk >nul
for %%f in (publish\android-build\*-Signed.aab) do copy /y "%%f" publish\android\Burrow%EDITION%.aab >nul
rmdir /s /q publish\android-build
echo.
echo Ready: %~dp0publish\android\Burrow%EDITION%.apk   (copy to your phone and open it to install)
echo        %~dp0publish\android\Burrow%EDITION%.aab   (for Google Play, if you ever publish there)
goto :eof
:fail
set OB_KEY_PASS=
echo Android build failed.
exit /b 1
