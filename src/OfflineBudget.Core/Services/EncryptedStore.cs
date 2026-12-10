using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OfflineBudget.Core.Models;

namespace OfflineBudget.Core.Services;

public sealed class WrongPasswordException : Exception
{
    public WrongPasswordException() : base("The password is incorrect, or the file has been damaged or tampered with.") { }
}

public sealed class InvalidBudgetFileException : Exception
{
    public InvalidBudgetFileException(string message) : base(message) { }
}

/// <summary>
/// Reads and writes the budget as a single encrypted file.
///
/// File layout (all integers little-endian):
///   [8]  magic "OBUDGET1"
///   [4]  PBKDF2 iteration count
///   [16] salt
///   [12] AES-GCM nonce (new random nonce on every save)
///   [16] AES-GCM authentication tag
///   [..] ciphertext of GZip(JSON(BudgetData))
///
/// The 40-byte header is authenticated as associated data, so any change to the file
/// (including the header) is detected. Key = PBKDF2-HMAC-SHA256(password, salt, iterations).
/// Only .NET built-in cryptography is used; nothing leaves the machine.
/// </summary>
public sealed class EncryptedStore : IDisposable
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("OBUDGET1");
    private const int SaltLen = 16, NonceLen = 12, TagLen = 16, KeyLen = 32;
    private const int HeaderLen = 8 + 4 + SaltLen + NonceLen;
    public const int DefaultIterations = 600_000;
    public const int MinPasswordLength = 8;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private byte[] _key;
    private byte[] _salt;
    private int _iterations;

    public string FilePath { get; private set; }

    private EncryptedStore(string path, byte[] key, byte[] salt, int iterations)
    {
        FilePath = path;
        _key = key;
        _salt = salt;
        _iterations = iterations;
    }

    public static string? ValidateNewPassword(string password, string confirm)
    {
        if (password.Length < MinPasswordLength) return $"Use at least {MinPasswordLength} characters.";
        if (password != confirm) return "The passwords don't match.";
        return null;
    }

    /// <summary>Creates a new encrypted budget file (overwrites if it exists).</summary>
    public static EncryptedStore Create(string path, string password, BudgetData data, int iterations = DefaultIterations)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLen);
        var key = DeriveKey(password, salt, iterations);
        var store = new EncryptedStore(path, key, salt, iterations);
        store.Save(data);
        return store;
    }

    /// <summary>Opens and decrypts an existing budget file.</summary>
    public static (EncryptedStore Store, BudgetData Data) Open(string path, string password)
    {
        var bytes = File.ReadAllBytes(path);
        var (iterations, salt) = ReadHeader(bytes);
        var key = DeriveKey(password, salt, iterations);
        try
        {
            var data = Decrypt(bytes, key);
            return (new EncryptedStore(path, key, salt, iterations), data);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
    }

    /// <summary>Checks a password against the one this store was opened with (for re-locking / password change).</summary>
    public bool VerifyPassword(string password)
    {
        var candidate = DeriveKey(password, _salt, _iterations);
        try { return CryptographicOperations.FixedTimeEquals(candidate, _key); }
        finally { CryptographicOperations.ZeroMemory(candidate); }
    }

    /// <summary>Encrypts and writes the budget. Writes to a temp file first and keeps the previous version as .bak.</summary>
    public void Save(BudgetData data) => WriteTo(FilePath, data, keepBackup: true);

    /// <summary>Writes an encrypted copy (same password) to another location, e.g. a USB stick.</summary>
    public void ExportCopy(string path, BudgetData data) => WriteTo(path, data, keepBackup: false);

    public void ChangePassword(string newPassword, BudgetData data)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLen);
        var key = DeriveKey(newPassword, salt, DefaultIterations);
        CryptographicOperations.ZeroMemory(_key);
        _key = key;
        _salt = salt;
        _iterations = DefaultIterations;
        Save(data);
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_key);
    }

    // ------------------------------------------------------------------ sync & quick-unlock helpers

    /// <summary>The encrypted file as bytes (e.g. to send to another device). Stamps changes first.</summary>
    public byte[] ExportBytes(BudgetData data)
    {
        SyncMerge.StampChanges(data);
        return Encrypt(data, _key, _salt, _iterations);
    }

    /// <summary>True if the file bytes were encrypted with the same password-derived key as this store.</summary>
    public bool UsesSameKey(byte[] fileBytes)
    {
        var (iterations, salt) = ReadHeader(fileBytes);
        return iterations == _iterations && CryptographicOperations.FixedTimeEquals(salt, _salt);
    }

    /// <summary>Decrypts another copy of this budget (from another device) that uses the same password.</summary>
    public bool TryDecryptSameKey(byte[] fileBytes, out BudgetData? data)
    {
        data = null;
        if (!UsesSameKey(fileBytes)) return false;
        try { data = Decrypt(fileBytes, _key); return true; }
        catch (WrongPasswordException) { return false; }
    }

    /// <summary>Decrypts a budget file's bytes with a password (for a copy whose password differs).</summary>
    public static BudgetData DecryptWithPassword(byte[] fileBytes, string password)
    {
        var (iterations, salt) = ReadHeader(fileBytes);
        var key = DeriveKey(password, salt, iterations);
        try { return Decrypt(fileBytes, key); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>
    /// A copy of the derived key (never the password). Used only to wrap it with the phone's
    /// hardware-backed, fingerprint-protected keystore for quick unlock.
    /// </summary>
    public byte[] CopyKey() => (byte[])_key.Clone();

    /// <summary>Opens a budget with a previously derived key (fingerprint unlock). Throws WrongPasswordException if it doesn't fit.</summary>
    public static (EncryptedStore Store, BudgetData Data) OpenWithKey(string path, byte[] key)
    {
        var bytes = File.ReadAllBytes(path);
        var (iterations, salt) = ReadHeader(bytes);
        var data = Decrypt(bytes, key);
        return (new EncryptedStore(path, (byte[])key.Clone(), salt, iterations), data);
    }

    // ---------------------------------------------------------------------------------

    private void WriteTo(string path, BudgetData data, bool keepBackup)
    {
        SyncMerge.StampChanges(data);
        var bytes = Encrypt(data, _key, _salt, _iterations);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(bytes);
            fs.Flush(flushToDisk: true);
        }
        if (keepBackup && File.Exists(path))
            File.Copy(path, path + ".bak", overwrite: true);
        File.Move(tmp, path, overwrite: true);
    }

    private static byte[] DeriveKey(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, KeyLen);

    private static (int Iterations, byte[] Salt) ReadHeader(byte[] bytes)
    {
        if (bytes.Length < HeaderLen + TagLen || !bytes.AsSpan(0, 8).SequenceEqual(Magic))
            throw new InvalidBudgetFileException("This isn't an Burrow file.");
        int iterations = BitConverter.ToInt32(bytes, 8);
        if (iterations < 10_000 || iterations > 50_000_000)
            throw new InvalidBudgetFileException("The budget file header is damaged.");
        return (iterations, bytes.AsSpan(12, SaltLen).ToArray());
    }

    private static byte[] Encrypt(BudgetData data, byte[] key, byte[] salt, int iterations)
    {
        byte[] plain;
        using (var ms = new MemoryStream())
        {
            using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                JsonSerializer.Serialize(gz, data, JsonOptions);
            plain = ms.ToArray();
        }

        var output = new byte[HeaderLen + TagLen + plain.Length];
        Magic.CopyTo(output, 0);
        BitConverter.GetBytes(iterations).CopyTo(output, 8);
        salt.CopyTo(output, 12);
        var nonce = output.AsSpan(12 + SaltLen, NonceLen);
        RandomNumberGenerator.Fill(nonce);

        var header = output.AsSpan(0, HeaderLen);
        var tag = output.AsSpan(HeaderLen, TagLen);
        var cipher = output.AsSpan(HeaderLen + TagLen);

        using var aes = new AesGcm(key, TagLen);
        aes.Encrypt(nonce, plain, cipher, tag, header);
        CryptographicOperations.ZeroMemory(plain);
        return output;
    }

    private static BudgetData Decrypt(byte[] bytes, byte[] key)
    {
        var header = bytes.AsSpan(0, HeaderLen);
        var nonce = bytes.AsSpan(12 + SaltLen, NonceLen);
        var tag = bytes.AsSpan(HeaderLen, TagLen);
        var cipher = bytes.AsSpan(HeaderLen + TagLen);
        var plain = new byte[cipher.Length];

        try
        {
            using var aes = new AesGcm(key, TagLen);
            aes.Decrypt(nonce, cipher, tag, plain, header);
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new WrongPasswordException();
        }

        try
        {
            using var ms = new MemoryStream(plain);
            using var gz = new GZipStream(ms, CompressionMode.Decompress);
            return JsonSerializer.Deserialize<BudgetData>(gz, JsonOptions)
                   ?? throw new InvalidBudgetFileException("The budget file is empty.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}
