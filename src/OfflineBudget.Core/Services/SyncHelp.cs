namespace OfflineBudget.Core.Services;

/// <summary>The "How to sync" instructions shown by both apps.</summary>
public static class SyncHelp
{
    public const string Title = "How to keep your phone and PC in sync";

    public static string Text(bool wifiAvailable) =>
$@"Your budget is one encrypted file on each device. Syncing merges the two copies: anything added or changed on either device is kept, the newest edit wins if the same thing was changed on both, and deletions carry across. After a sync, both devices have exactly the same budget.

Both copies need to be the same budget. If you haven't already, put your PC budget on the phone first (or the other way round) using ""Open a budget file from your PC"" on the phone's unlock screen. Using the same password on both devices makes syncing quickest.

━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
METHOD 1: SYNC BY FILE (works in every edition, no network at all)
━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

Bring the phone's changes to the PC:
 1. On the phone: More → Sync → ""Save a sync file for your PC"". Save it to Downloads.
 2. Connect the phone to the PC with a USB cable. On the phone, choose ""File transfer"" when asked.
 3. In File Explorer, copy the file from the phone's Download folder to your PC (e.g. your Desktop).
 4. On the PC: Sync → ""Sync with a file from your phone…"" and pick that file.

Send the PC's changes back to the phone:
 5. On the PC, click ""Save a sync file for your phone…"" (it offers this right after step 4).
 6. Copy that file onto the phone's Download folder with File Explorer.
 7. On the phone: More → Sync → ""Sync with a file from your PC…"" and pick it.

Both devices now match. A USB stick or SD card works instead of the cable too.
Tip: delete the sync files from Downloads afterwards. They're encrypted, but there's no need to keep them.

━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
METHOD 2: SYNC OVER WI-FI (optional Wi-Fi edition only)
━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
{(wifiAvailable ? "" : @"
This copy of the app is the OFFLINE edition, so Wi-Fi sync isn't included. Android blocks it from using the network at all.
To use Wi-Fi sync, install the Wi-Fi editions on BOTH devices (build them with publish.bat wifi and build-android.bat wifi). Your budget carries over when you switch editions.
")}
 1. Make sure both devices are on the same home Wi-Fi.
 2. On the phone: More → Sync → ""Start Wi-Fi sync"". It shows an address (like 192.168.1.23) and a 6-digit code.
 3. On the PC: Sync → type the address and code → ""Sync now"".
 4. Both devices merge and end up identical. The phone stops listening as soon as it's done (or after 3 minutes).

Privacy for Wi-Fi sync: the devices talk directly to each other over your home network. Nothing goes to the internet or any server. Only home-network addresses are allowed. The code is needed to connect, and everything sent is encrypted with it, on top of your budget's own encryption.";
}
