# Burrow

A private, fully offline zero-based budgeting app for **Windows** (C# / WPF, .NET 8) and **Android** (.NET MAUI, .NET 10). Both apps share the same core code and the same encrypted `.obudget` file, so you can move your budget between PC and phone.

- **Zero-based / envelope budgeting.** Income goes into *Ready to Assign*, and you give every pound a job. Leftovers and overspending carry over.
- **Budget periods that follow your pay day.** With a pay day of the 25th, periods run 25th to 24th.
- **Multiple accounts.** Current, savings, credit card and cash, with transfers between them.
- **Bank CSV import.** Monzo, Starling, Barclays, Lloyds, Halifax, NatWest/RBS, Santander and HSBC are recognised automatically. Any other bank works with the column mapper, and the layout can be saved. Duplicates are skipped and auto-categorise rules are applied.
- **Bills & subscriptions.** Due-soon reminders, *Mark paid*, monthly and yearly subscription totals, and a *Fund bills* button on the budget.
- **Savings goals.** Target amount and date, progress bars, and how much to assign this period to stay on track.
- **Reports.** Spending by category or group, and income vs spending over the last 12 periods.
- **Password-encrypted file.** AES-256-GCM, with the key derived from your password using PBKDF2-SHA256 at 600,000 iterations. The app auto-locks when idle.

## Privacy: how "offline" is guaranteed

1. **No networking code.** Nothing in the source uses `HttpClient`, `WebClient`, sockets or DNS, and the SDK's default `using System.Net.Http` is removed in every project. You can check this yourself:
   ```
   findstr /s /i /m "HttpClient WebClient WebRequest Socket TcpClient Dns." src\*.cs
   ```
   That should print nothing.
2. **No third-party packages.** There are no NuGet dependencies. `nuget.config` clears all package sources, so even building the app never touches the internet. Encryption, JSON, compression and the charts all come from .NET itself.
3. **No telemetry, no update checks, no web links.** The build scripts also set `DOTNET_CLI_TELEMETRY_OPTOUT=1` for the .NET CLI.
4. **Optional firewall lock.** `scripts\block-network.ps1` adds Windows Firewall rules that block the exe from all network traffic.
5. **Your data stays local.** The default file location is `%LOCALAPPDATA%\OfflineBudget\budget.obudget`, which OneDrive doesn't sync (unlike Documents or Desktop). The app warns you if you pick a folder that looks cloud-synced.

### What's stored where

| Location | Contents |
|---|---|
| `budget.obudget` (wherever you chose) | Everything, encrypted |
| `budget.obudget.bak` | The previous save, encrypted with the same password |
| `%LOCALAPPDATA%\OfflineBudget\last-file.txt` | Only the path of the last file you opened, no budget data |

There is **no password recovery**. If the password is lost, the file can't be opened by you or anyone else. Keep the password in a password manager.

## Build & run

You need the .NET 8 SDK (`dotnet --list-sdks` should show 8.x). Visual Studio 2022 works too: open `OfflineBudget.sln`.

```
build.bat        → src\OfflineBudget\bin\Release\net8.0-windows10.0.19041.0\Burrow.exe
run-tests.bat    → 40 tests covering encryption, budget maths, every bank CSV format, sync and receipt reading
publish.bat      → publish\Burrow.exe (a ready-to-run folder you can move anywhere; pin the exe to Start)
release.bat      → release\*.zip (+ .apk with "release.bat android"): the files to attach to a public release
```

`publish.bat` makes a framework-dependent build for your own PC: `Burrow.exe` plus its DLLs. Keep the folder together. The PC running it needs the .NET 8 Desktop Runtime, which is already installed wherever the SDK is.

`release.bat` makes the downloads for other people: a single self-contained `Burrow.exe` per edition, zipped, with .NET included so nothing needs installing (Windows 10 version 2004 or newer, 64-bit). It also writes `SHA256SUMS.txt` so people can check their download. To include the Android apps, run `release.bat android`. Sign them with your own key first (see *Signing* below).

Nothing in the build or the app depends on the machine it was built on. The app finds its data folder (`%LOCALAPPDATA%\OfflineBudget`) for whoever runs it, and release builds don't embed local file paths.

## How the budget works

- **Ready to Assign** = all income and starting balances, minus everything assigned, minus uncategorised spending. Aim for £0.
- **Available** for a category = what was carried over + what you assigned this period + this period's activity. Red means overspent: either move money from another category, or press *Cover overspending*.
- **Credit cards.** Card spending goes into normal categories. Paying the card off is a **transfer** from your current account, which doesn't change the budget. If the card already had a balance owed when you added it, that negative starting balance reduces Ready to Assign.
- **Refunds.** Record money in against the category you spent from, and it goes back into that envelope.
- **Bills.** Use *Mark paid* if you enter bills by hand. If the payment comes in through a CSV import, use *Skip* instead so it isn't counted twice.

## CSV import tips

Download a CSV statement from your bank's website or app, then go to *Transactions → Import bank CSV…*. Banks occasionally change their export layout. If one stops being recognised, map the columns once and click *Save*. After that, the layout is remembered.

Use *Set category…* on a group of imported transactions with the same payee to create a rule, so future imports from that payee are categorised automatically.

## Scanning receipts and invoices

*Transactions → 📷 Scan receipt…* (PC) or *Transactions → 📷 Scan* (Android) turns a receipt photo or a PDF invoice into a payment you check before it's added.

- **PC:** pick a photo (JPG, PNG, HEIC…) or a PDF. The text is read by Windows' own built-in text recognition (`Windows.Media.Ocr`); PDFs are drawn with Windows' built-in PDF renderer (first 3 pages).
- **Android:** take a photo, choose one, or choose a PDF. The text is read by Google ML Kit's *bundled* text model, which ships inside the APK and runs on the phone. ML Kit's usage-reporting components are removed from the manifest, and the offline edition has no INTERNET permission anyway.
- Burrow then guesses the **shop or company, the total, the date and any VAT**. It looks for "Total / Amount due / Balance due", ignores subtotals, change and savings, and prefers the invoice date over the due date. If you've paid that shop before, it suggests the category you used last time; tick *Always use this category for this shop* to make a rule.
- It warns you if a payment with the same amount in the same account already exists within a few days, for example one you've already imported from CSV.
- The picture is never stored in your budget, and nothing leaves the device. On Android the temporary copy is deleted after the scan.

Photos work best flat, well lit and filling the frame. Long receipts may need a second photo of the bottom half. Sample files to try are in `samples\`.

**Building note:** the PC app uses Windows' text recognition, so the *first* build downloads Microsoft's Windows SDK reference package (`Microsoft.Windows.SDK.NET.Ref`) from nuget.org. `nuget.config` allows that one package and nothing else. The finished app still never touches the network.

## Project layout

```
src/OfflineBudget.Core/     shared logic: models, EncryptedStore, BudgetEngine, CsvImporter, SyncMerge, ReceiptParser
src/OfflineBudget/          Windows app (WPF): windows, views, dialogs, charts, Windows OCR
src/OfflineBudget.Mobile/   Android app (.NET MAUI): pages, fingerprint unlock, ML Kit receipt reader
src/OfflineBudget.LanSync/  optional Wi-Fi sync, only compiled into the Wi-Fi editions
tests/OfflineBudget.Tests/  dependency-free test runner (run-tests.bat)
samples/                    a fictional receipt photo and PDF invoice for trying the scanner
scripts/block-network.ps1   optional Windows Firewall rule that blocks Burrow.exe from the network
*.bat                       build, publish, release and signing helpers
```

The project and namespace names still say `OfflineBudget` (the app's original name). That's also why the data folder is `%LOCALAPPDATA%\OfflineBudget` and the Android ID is `uk.offlinebudget.app`. They were kept so existing installs and budgets carry on working.

## Android app

`src/OfflineBudget.Mobile` is the Android version. It has the same features as the desktop app, in a phone layout: Budget, Transactions, Bills, Goals and More (Accounts, Reports, CSV import, Settings).

### Build it

```
build-android.bat   → publish\android\Burrow.apk  (install on a phone)
                      publish\android\Burrow.aab  (only needed for Google Play)
```

You need the .NET 10 SDK with the `maui-android` workload (`dotnet workload install maui-android`, run as admin), plus Android Studio for its JDK and the Android SDK. Unlike the desktop app, the first Android build downloads Microsoft's MAUI packages from nuget.org (see `src\OfflineBudget.Mobile\nuget.config`). Nothing is downloaded when the app runs.

### Signing (do this before installing on your real phone)

Android only lets an app update itself if every version is signed with the same key. Run `make-signing-key.bat` once. It asks you to choose a password. After that, `build-android.bat` asks for that password and signs with your key. Back up the `android-signing` folder and the password: if you lose them, future versions can't update the installed app (you'd have to export your budget, uninstall and reinstall). Without a key, builds are signed with the .NET debug key, which is fine for testing.

### Install it

Copy `Burrow.apk` to the phone, by USB cable or any other way, and open it. Android will ask you to allow installs from that source (Files, Chrome and so on). Allow it, install, then turn the setting off again.

### How "offline" is enforced on Android

- **Android itself blocks the network.** The Release manifest (`Platforms\Android\AndroidManifest.Release.xml`) strips the `INTERNET` permission with `tools:node="remove"`, so the OS refuses any connection from the app, even one a library tried to make. Check it yourself with:
  `aapt2 dump permissions publish\android\Burrow.apk`
  This should list no INTERNET permission. Debug builds get INTERNET added automatically for the debugger, so only install Release builds.
- **No cloud backup.** Google Drive backup and device-to-device transfer are turned off (`allowBackup=false` plus `data_extraction_rules.xml`).
- **Camera only when asked.** Apart from fingerprint, the only permission the app requests is the camera, for receipt photos. Android asks you the first time you tap *Take a photo*.
- **Private storage.** The budget lives in the app's private storage, so other apps can't read it. Files you import or export go through Android's file picker, which only gives the app the one file you choose, so it needs no storage permission.
- **Hidden in recent apps.** The app's content is hidden in the recent-apps switcher, and screenshots are blocked. You can turn this off in Settings.
- **Auto-lock.** The app locks when you've been away from it for longer than the time set in Settings.

### Moving your budget between PC and phone

- **PC to phone:** copy your `.obudget` file to the phone, then on the unlock screen choose *Open a budget file from your PC…*.
- **Phone to PC:** go to *Settings → Save an encrypted copy…*, copy the file to your PC, and open it in the desktop app.

There's no live sync, because that would need a network. Edit on one device at a time.

### Sharing it with other people

Other people can install the APK the same way. A few things to tell them:

- **Choices for non-UK users.** New budgets can use UK or general starter categories, and other currencies (€, $, ₹, R…). US-style month-first dates in bank CSVs are handled.
- **Google's sideloading changes.** Google is rolling out developer verification for apps installed outside the Play Store. It starts in a few countries from 30 Sept 2026 and goes global in 2027. Unverified apps will still install, but through a longer process. Registering as a hobbyist ("limited distribution") in the Android Developer Console avoids that.
- **Google Play.** Play costs a one-off $25 and needs a 14-day closed test with 12 testers for new personal accounts. Use the `.aab` file for it.

### Test builds

`-p:ObScreenshots=true` produces a build that opens a demo budget without a password and allows screenshots. It's for checking the UI in an emulator only. Never give that build to anyone.

## Syncing phone and PC

Both apps have a **Sync** page, with a **How to sync** button that walks through the steps.

- **Sync by file** works in every edition and uses no network. On one device, save a sync file. Copy it to the other device by USB cable or stick, then choose "Sync with a file…" there. Do the same in the other direction and both devices match.
- **Wi‑Fi sync** is optional and needs the Wi‑Fi editions on both devices:
  - Build them with `publish.bat wifi` (→ `publish-wifi\Burrow.exe`) and `build-android.bat wifi` (→ `publish\android\Burrow-WifiSync.apk`).
  - To sync, the phone shows an address and a 6‑digit code, and you type them into the PC.
  - The devices talk directly over your home network, and the code refuses any address that isn't a home-network one.
  - The trade-off: the Wi‑Fi Android edition must hold the INTERNET permission, so Android itself no longer blocks it from going online. Only the app's own code does. The default offline editions contain none of this code.
  - `scripts\block-network.ps1` would also block Wi‑Fi sync on the PC.
  - Both editions share the same app ID and data, so you can switch between them without losing anything.

How the merge works:
- Every record gets a "last changed" time when it's saved, and deletions are remembered.
- A merge keeps everything added on either side.
- If the same item was edited on both devices, the newest edit wins.
- A deletion beats an older edit.
- Two budgets that were created separately are never merged.

## Fingerprint unlock (Android)

Turn it on in Settings → Privacy & security.

- **Your password is never stored.** The budget's key is wrapped by a key held in the phone's secure hardware, which can only be used after a fingerprint check (BiometricPrompt with a CryptoObject).
- **New fingerprints switch it off.** If a new fingerprint is added to the phone, Android invalidates that key and the app goes back to asking for your password.
- **The password always works too.**
- **Changing the password, or replacing the budget file, turns fingerprint unlock off.** Switch it on again afterwards.

## Licence

MIT. See [LICENSE](LICENSE). Burrow comes with no warranty: keep your own backups of your budget file.
