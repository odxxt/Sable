using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace SableLatch.Core;

public sealed record SealedBox(byte[] Nonce, byte[] Ciphertext, byte[] Tag);
internal enum PasswordKdf { Legacy, Current }

public interface IDeviceProtector
{
    byte[] Protect(byte[] bytes);
    byte[] Unprotect(byte[] bytes);
}

public static class Crypto
{
    public static byte[] Random(int count = 32) => RandomNumberGenerator.GetBytes(count);
    public static byte[] Derive(string password, byte[] salt) => Derive(password, salt, PasswordKdf.Legacy);

    internal static byte[] Derive(string password, byte[] salt, PasswordKdf profile)
    {
        if (salt is not { Length: 16 }) throw new InvalidDataException("Invalid salt.");
        // Allow only reviewed, format-defined costs. Never allocate from a file-supplied number.
        var memoryKiB = profile switch
        {
            PasswordKdf.Legacy => 64 * 1024,
            PasswordKdf.Current => 128 * 1024,
            _ => throw new InvalidDataException("Unsupported password key derivation profile.")
        };
        var input = Encoding.UTF8.GetBytes(password);
        try
        {
            using var kdf = new Argon2id(input) { Salt = salt, MemorySize = memoryKiB, Iterations = 3, DegreeOfParallelism = 1 };
            return kdf.GetBytes(32);
        }
        finally { CryptographicOperations.ZeroMemory(input); }
    }
    public static SealedBox Seal(byte[] key, ReadOnlySpan<byte> plaintext, string context)
    {
        var nonce = Random(12); var cipher = new byte[plaintext.Length]; var tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plaintext, cipher, tag, Encoding.UTF8.GetBytes(context));
        return new(nonce, cipher, tag);
    }
    public static byte[] Open(byte[] key, SealedBox box, string context)
    {
        if (box.Nonce.Length != 12 || box.Tag.Length != 16 || box.Ciphertext.Length > 256 * 1024 * 1024) throw new InvalidDataException("Invalid encrypted record.");
        var clear = new byte[box.Ciphertext.Length];
        try { using var aes = new AesGcm(key, 16); aes.Decrypt(box.Nonce, box.Ciphertext, box.Tag, clear, Encoding.UTF8.GetBytes(context)); return clear; }
        catch { CryptographicOperations.ZeroMemory(clear); throw; }
    }
    public static string NewRecoveryKey()
    {
        var raw = Random();
        try
        {
            var body = Convert.ToHexString(raw);
            var checksum = Convert.ToHexString(SHA256.HashData(raw))[..8];
            return "SL1-" + string.Join('-', Enumerable.Range(0, 8).Select(i => body.Substring(i * 8, 8))) + "-" + checksum;
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }
    public static byte[] ParseRecoveryKey(string formatted)
    {
        var text = string.Concat(formatted.Where(c => !char.IsWhiteSpace(c) && c != '-')).ToUpperInvariant();
        if (text.Length != 75 || !text.StartsWith("SL1", StringComparison.Ordinal)) throw new CryptographicException("Recovery key format is invalid.");
        byte[] raw;
        try { raw = Convert.FromHexString(text.Substring(3, 64)); } catch (FormatException) { throw new CryptographicException("Recovery key format is invalid."); }
        if (Convert.ToHexString(SHA256.HashData(raw))[..8] != text[^8..]) { CryptographicOperations.ZeroMemory(raw); throw new CryptographicException("Recovery key checksum does not match."); }
        return raw;
    }
    public static void RequirePassword(string password)
    {
        if (password.Length > 1024 || password.EnumerateRunes().Count() < 15)
            throw new ArgumentException("Use at least 15 characters and at most 1,024 UTF-16 units.");
        if (IsPredictable(password)) throw new ArgumentException("This password is easy to guess. Try a longer passphrase with independently chosen random words.");
    }

    // Match whole choices locally. Never send candidates to a service or forbid words inside a phrase.
    private static readonly HashSet<string> CommonPasswords = new(StringComparer.OrdinalIgnoreCase)
    {
        "password1234567", "password12345678", "password123456789", "password1234567890",
        "passwordpassword", "passwordpassword1", "administrator123", "administrator1234",
        "qwertyuiopasdfghjkl", "qwertyuiopasdfghjklzxcvbnm", "1234567890qwerty", "qwerty123456789",
        "letmeinletmein1", "changemechangeme", "thisismypassword", "thisisapassword",
        "correct horse battery staple", "correcthorsebatterystaple", "sablepassword123", "sablepassword1234"
    };

    private static bool IsPredictable(string password)
    {
        var text = password.Trim();
        if (text.Length == 0 || CommonPasswords.Contains(text)) return true;
        var value = text.AsSpan();
        foreach (var run in new[] { "abcdefghijklmnopqrstuvwxyz", "zyxwvutsrqponmlkjihgfedcba", "qwertyuiopasdfghjklzxcvbnm" })
            if (run.AsSpan().Contains(value, StringComparison.OrdinalIgnoreCase)) return true;
        // A short repeated pattern, including a partial final repetition.
        for (var period = 1; period <= Math.Min(10, value.Length - 5); period++)
            if (value[period..].Equals(value[..^period], StringComparison.OrdinalIgnoreCase)) return true;
        return value.Length < 2;
    }
}
