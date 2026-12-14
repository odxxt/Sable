using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Kems;
using Org.BouncyCastle.Crypto.Parameters;

namespace SableLatch.Core;

public sealed class BackupCapability
{
    public string Format { get; set; } = Backups.LegacyFormat;
    public byte[] PublicKey { get; set; } = [];
    public byte[] PasswordSalt { get; set; } = [];
    public SealedBox PrivateKey { get; set; } = null!;
}
public sealed class RecoveryPackage
{
    public Guid VaultId { get; set; }
    public SealedBox RecoveryGate { get; set; } = null!;
    public SealedBox Data { get; set; } = null!;
    public Dictionary<Guid, byte[]> Attachments { get; set; } = [];
}
public sealed class BackupArchive
{
    public string Format { get; set; } = Backups.LegacyFormat;
    public BackupCapability Capability { get; set; } = null!;
    public byte[] WrappedKey { get; set; } = [];
    public SealedBox Archive { get; set; } = null!;
}
public static class Backups
{
    internal const string LegacyFormat = "SableLatchBackup/1";
    private const string RsaFormat = "SableLatchBackup/2";
    private const string CurrentFormat = "SableBackup/3";
    private static readonly MLKemParameters Kem = MLKemParameters.ml_kem_1024;

    public static BackupCapability Configure(string password)
    {
        Crypto.RequirePassword(password);
        var salt = Crypto.Random(16);
        var key = Crypto.Derive(password, salt, PasswordKdf.Current);
        byte[]? privateKey = null;
        try
        {
            privateKey = Crypto.Random(64); // FIPS 203 key-generation seeds d and z.
            var pair = MLKemPrivateKeyParameters.FromSeed(Kem, privateKey);
            return new()
            {
                Format = CurrentFormat, PasswordSalt = salt, PublicKey = pair.GetPublicKeyEncoded(),
                PrivateKey = Crypto.Seal(key, privateKey, CurrentFormat + "/private")
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (privateKey is not null) CryptographicOperations.ZeroMemory(privateKey);
        }
    }
    public static byte[] Create(VaultStore store)
    {
        var capability = store.Document?.Backup ?? throw new InvalidOperationException("Set a backup password first.");
        var format = capability.Format;
        if (format is not (LegacyFormat or RsaFormat or CurrentFormat)) throw new InvalidDataException("Unsupported backup format.");
        var inner = Codec.Encode(store.RecoveryPackage());
        var key = new byte[32];
        try
        {
            byte[] wrapped;
            if (format == CurrentFormat)
            {
                var kem = new MLKemEncapsulator(Kem);
                kem.Init(MLKemPublicKeyParameters.FromEncoding(Kem, capability.PublicKey));
                wrapped = new byte[kem.EncapsulationLength];
                kem.Encapsulate(wrapped, key);
            }
            else
            {
                using var rsa = RSA.Create();
                rsa.ImportSubjectPublicKeyInfo(capability.PublicKey, out _);
                RandomNumberGenerator.Fill(key);
                wrapped = rsa.Encrypt(key, RSAEncryptionPadding.OaepSHA256);
            }
            var result = Codec.Encode(new BackupArchive { Format = format, Capability = capability, WrappedKey = wrapped, Archive = Crypto.Seal(key, inner, format + "/archive") });
            if (result.Length > 256 * 1024 * 1024) throw new InvalidDataException("This vault exceeds the current 256 MB backup archive limit.");
            return result;
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(inner); }
    }
    public static RecoveryPackage Open(byte[] archive, string password)
    {
        if (archive.Length > 256 * 1024 * 1024) throw new InvalidDataException("Backup exceeds this version's 256 MB limit.");
        var b = Codec.Decode<BackupArchive>(archive);
        if (b.Format is not (LegacyFormat or RsaFormat or CurrentFormat) || b.Capability?.Format != b.Format)
            throw new InvalidDataException("Unsupported backup format.");
        if (b.Format == CurrentFormat && (b.WrappedKey is not { Length: 1568 } || b.Capability.PublicKey is not { Length: 1568 } || b.Capability.PrivateKey?.Ciphertext is not { Length: 64 }))
            throw new InvalidDataException("Invalid ML-KEM backup.");
        var profile = b.Format == LegacyFormat ? PasswordKdf.Legacy : PasswordKdf.Current;
        var key = Crypto.Derive(password, b.Capability.PasswordSalt, profile); byte[]? pk = null; byte[]? archiveKey = null; byte[]? clear = null;
        try
        {
            pk = Crypto.Open(key, b.Capability.PrivateKey, b.Format + "/private");
            if (b.Format == CurrentFormat)
            {
                var pair = MLKemPrivateKeyParameters.FromSeed(Kem, pk);
                if (!CryptographicOperations.FixedTimeEquals(pair.GetPublicKeyEncoded(), b.Capability.PublicKey))
                    throw new CryptographicException("Invalid backup public key.");
                var kem = new MLKemDecapsulator(Kem);
                kem.Init(pair);
                archiveKey = new byte[kem.SecretLength];
                kem.Decapsulate(b.WrappedKey, archiveKey);
            }
            else
            {
                using var rsa = RSA.Create(); rsa.ImportPkcs8PrivateKey(pk, out _);
                archiveKey = rsa.Decrypt(b.WrappedKey, RSAEncryptionPadding.OaepSHA256);
            }
            clear = Crypto.Open(archiveKey, b.Archive, b.Format + "/archive");
            return Codec.Decode<RecoveryPackage>(clear);
        }
        finally { CryptographicOperations.ZeroMemory(key); if (pk is not null) CryptographicOperations.ZeroMemory(pk); if (archiveKey is not null) CryptographicOperations.ZeroMemory(archiveKey); if (clear is not null) CryptographicOperations.ZeroMemory(clear); }
    }
    public static string Save(VaultStore store, string directory, int keep)
    {
        if (keep is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(keep));
        Directory.CreateDirectory(directory);
        var prefix = "SableLatch-" + store.VaultId.ToString("N") + "-";
        var path = Path.Combine(directory, prefix + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff") + ".sablebackup");
        VaultStore.AtomicWrite(path, Create(store));
        // Retention only touches this vault's generated archives, after successful write.
        foreach (var old in Directory.EnumerateFiles(directory, prefix + "*.sablebackup").OrderByDescending(Path.GetFileName).Skip(keep)) File.Delete(old);
        return path;
    }
}
