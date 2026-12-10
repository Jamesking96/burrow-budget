using Android.Security.Keystore;
using AndroidX.Biometric;
using AndroidX.Core.Content;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace OfflineBudget.Mobile;

/// <summary>
/// Fingerprint (biometric) unlock.
///
/// How it stays secure:
///  * Your password is never stored. The budget's derived key is encrypted with an AES key that
///    lives inside Android's hardware-backed keystore and can only be used after a successful
///    strong-biometric check (BiometricPrompt + CryptoObject). The app never sees that key.
///  * If someone adds a new fingerprint to the phone, Android permanently invalidates the key,
///    so fingerprint unlock turns itself off and your password is needed again.
///  * Your password always works too ("Use password").
/// </summary>
public static class Fingerprint
{
    private const string KeyAlias = "offlinebudget_fingerprint_v1";
    private const string PrefBlob = "fp_blob";
    private const string PrefIv = "fp_iv";

    public static bool IsAvailable
    {
        get
        {
            try { return BiometricManager.From(Android.App.Application.Context).CanAuthenticate(BiometricManager.Authenticators.BiometricStrong) == BiometricManager.BiometricSuccess; }
            catch { return false; }
        }
    }

    public static bool IsEnabled => Preferences.Default.ContainsKey(PrefBlob) && Preferences.Default.ContainsKey(PrefIv);

    public static void Disable()
    {
        Preferences.Default.Remove(PrefBlob);
        Preferences.Default.Remove(PrefIv);
        try
        {
            var ks = KeyStore.GetInstance("AndroidKeyStore")!;
            ks.Load(null);
            if (ks.ContainsAlias(KeyAlias)) ks.DeleteEntry(KeyAlias);
        }
        catch { }
    }

    /// <summary>Turns fingerprint unlock on for the given budget key. Returns an error message, or null on success.</summary>
    public static async Task<string?> EnableAsync(byte[] budgetKey)
    {
        try
        {
            Disable();
            var key = CreateKey();
            var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
            cipher.Init(CipherMode.EncryptMode, key);
            var authed = await PromptAsync(cipher, "Turn on fingerprint unlock", "Touch the fingerprint sensor to confirm");
            if (authed is null) { Disable(); return "Fingerprint unlock wasn't turned on."; }
            var blob = authed.DoFinal(budgetKey)!;
            var iv = authed.GetIV()!;
            Preferences.Default.Set(PrefBlob, Convert.ToBase64String(blob));
            Preferences.Default.Set(PrefIv, Convert.ToBase64String(iv));
            return null;
        }
        catch (Exception ex)
        {
            Disable();
            return "Couldn't turn on fingerprint unlock: " + ex.Message;
        }
    }

    /// <summary>Asks for a fingerprint and returns the budget key. Key is null if cancelled; Error explains failures.</summary>
    public static async Task<(byte[]? Key, string? Error)> UnlockAsync()
    {
        try
        {
            var key = GetKey();
            if (key is null || !IsEnabled) { Disable(); return (null, "Fingerprint unlock is off. Use your password."); }
            var iv = Convert.FromBase64String(Preferences.Default.Get(PrefIv, ""));
            var blob = Convert.FromBase64String(Preferences.Default.Get(PrefBlob, ""));
            var cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
            try { cipher.Init(CipherMode.DecryptMode, key, new GCMParameterSpec(128, iv)); }
            catch (KeyPermanentlyInvalidatedException)
            {
                Disable();
                return (null, "The fingerprints on this phone changed, so fingerprint unlock was turned off for safety. Unlock with your password, then turn it back on in Settings.");
            }
            var authed = await PromptAsync(cipher, "Unlock Burrow", "Touch the fingerprint sensor");
            if (authed is null) return (null, null); // cancelled: use the password instead
            return (authed.DoFinal(blob), null);
        }
        catch (Exception ex)
        {
            return (null, "Fingerprint unlock failed: " + ex.Message);
        }
    }

    private static IKey CreateKey()
    {
        var gen = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore")!;
        var builder = new KeyGenParameterSpec.Builder(KeyAlias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
            .SetKeySize(256)
            .SetUserAuthenticationRequired(true)
            .SetInvalidatedByBiometricEnrollment(true);
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
            builder.SetUserAuthenticationParameters(0, (int)KeyPropertiesAuthType.BiometricStrong);
        gen.Init(builder.Build());
        return gen.GenerateKey()!;
    }

    private static IKey? GetKey()
    {
        var ks = KeyStore.GetInstance("AndroidKeyStore")!;
        ks.Load(null);
        return ks.ContainsAlias(KeyAlias) ? ks.GetKey(KeyAlias, null) : null;
    }

    private static Task<Cipher?> PromptAsync(Cipher cipher, string title, string subtitle)
    {
        var tcs = new TaskCompletionSource<Cipher?>();
        var activity = MainActivity.Instance ?? throw new InvalidOperationException("App isn't ready yet.");
        activity.RunOnUiThread(() =>
        {
            try
            {
                var prompt = new BiometricPrompt(activity, ContextCompat.GetMainExecutor(activity), new Callback(tcs));
                var info = new BiometricPrompt.PromptInfo.Builder()
                    .SetTitle(title)
                    .SetSubtitle(subtitle)
                    .SetNegativeButtonText("Use password")
                    .SetAllowedAuthenticators(BiometricManager.Authenticators.BiometricStrong)
                    .Build();
                prompt.Authenticate(info, new BiometricPrompt.CryptoObject(cipher));
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    private sealed class Callback : BiometricPrompt.AuthenticationCallback
    {
        private readonly TaskCompletionSource<Cipher?> _tcs;
        public Callback(TaskCompletionSource<Cipher?> tcs) => _tcs = tcs;
        public override void OnAuthenticationSucceeded(BiometricPrompt.AuthenticationResult result) => _tcs.TrySetResult(result.CryptoObject?.Cipher);
        public override void OnAuthenticationError(int errorCode, Java.Lang.ICharSequence errString) => _tcs.TrySetResult(null);
        public override void OnAuthenticationFailed() { } // finger not recognised: the prompt stays open for another try
    }
}
