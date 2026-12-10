@echo off
rem Creates YOUR private signing key for the Android app (run once).
rem Android only lets an app update itself if every version is signed with the same key,
rem so back up the android-signing folder (and the password) somewhere safe. Never share it.
setlocal
cd /d "%~dp0"
if "%JAVA_HOME%"=="" if exist "C:\Program Files\Android\Android Studio\jbr\bin\keytool.exe" set "JAVA_HOME=C:\Program Files\Android\Android Studio\jbr"
if exist "android-signing\offlinebudget.keystore" (echo A key already exists in android-signing\. Not overwriting. & exit /b 1)
if not exist android-signing mkdir android-signing
"%JAVA_HOME%\bin\keytool.exe" -genkeypair -v -keystore android-signing\offlinebudget.keystore -alias offlinebudget -keyalg RSA -keysize 3072 -validity 10000
echo.
echo Done. Back up android-signing\offlinebudget.keystore and remember its password.
