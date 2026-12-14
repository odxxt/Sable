using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Konscious.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;
using SableLatch.Core;

internal static class SecurityRecordTests
{
    public static void Run(Func<string, string> directory, IDeviceProtector device,
        Action<bool, string> check, Action<Action, string> reject)
    {
        const string password = "Synthetic-record-test-passphrase";
        const string backupPassword = "Independent-synthetic-archive-test";
        using var vault = new VaultStore(directory("record-isolation"), device);
        var recovery = vault.Create(password);
        const string canary = "private-test-marker";
        vault.Mutate(d =>
        {
            d.QuickUnlock = PinConfiguration.Create("532177");
            d.Backup = Backups.Configure(backupPassword);
            d.Items.Add(new() { Label = "Desk", Payload = JsonSerializer.SerializeToElement(new { text = canary + "-value" }),
                ScriptValues = new() { ["value1"] = canary + "-script" }, Advanced = new() { Action = new() { Target = canary + "-target" } } });
            d.Items.Add(new() { Label = "Lab", Payload = JsonSerializer.SerializeToElement(new { text = canary + "-other" }) });
        });
        var initial = Codec.Decode<VaultEnvelope>(File.ReadAllBytes(vault.FilePath));
        var recoveryBytes = Crypto.ParseRecoveryKey(recovery);
        var rootKey = Crypto.Open(recoveryBytes, initial.RecoveryGate, $"SableLatch/1/{vault.VaultId:D}/recovery");
        var indexPurpose = $"SableLatch/1/{vault.VaultId:D}/data";
        JsonObject ReadIndex(VaultEnvelope envelope)
        {
            var bytes = Crypto.Open(rootKey, envelope.Data, indexPurpose);
            try { return JsonNode.Parse(bytes)!.AsObject(); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        try
        {
            var index = ReadIndex(initial);
            check((int?)index["version"] == 2 && index.ToJsonString().Contains("Desk") &&
                !index.ToJsonString().Contains(canary), "Opening the authenticated index exposes display metadata only for private entry contents");
            vault.Mutate(d => d.Items[0].Label = "Renamed");
            var envelope = Codec.Decode<VaultEnvelope>(File.ReadAllBytes(vault.FilePath));
            var renamed = ReadIndex(envelope);
            check(JsonNode.DeepEquals(index["items"]![0]!["payload"], renamed["items"]![0]!["payload"]),
                "Renaming an entry reuses its sealed private fields");
            var previous = vault.Document!.Items[0];
            using var ticket = vault.CreateQuickUnlockSession()!;
            vault.Lock();
            reject(() => previous.Field("text"), "Previously displayed entries lose private-field access on lock");
            vault.UnlockWithPin("532177", ticket);
            reject(() => previous.Field("text"), "PIN unlock cannot revive an earlier session's entry references");
            check(vault.Document!.Items[0].ScriptValues["value1"] == canary + "-script", "PIN session opens selected script values on demand");
            check(vault.Document.Items[0].Advanced!.Action!.Target == canary + "-target", "A saved action target stays private while its action icon remains available");
            TestBackups(vault, backupPassword, check, reject);
            var package = Backups.Open(Backups.Create(vault), backupPassword);
            vault.Lock();
            // Model a damaged index in a disposable vault we created and know the key for.
            // Copying one valid ciphertext to another entry must fail its ID binding.
            var items = renamed["items"]!;
            items[1]!["payload"] = items[0]!["payload"]!.DeepClone();
            envelope.Data = Crypto.Seal(rootKey, JsonSerializer.SerializeToUtf8Bytes(renamed), indexPurpose);
            File.WriteAllBytes(vault.FilePath, Codec.Encode(envelope));
            vault.Unlock(password);
            var damaged = vault.Document!.Items[1];
            check(damaged.Label == "Lab" && damaged.Appearance.HasAction && vault.Document.Items[0].Field("text") == canary + "-value",
                "Password unlock, browsing and opening one entry do not open another entry's private record");
            vault.Mutate(d => d.Settings.ClipboardSeconds = 31);
            reject(() => damaged.Field("text"), "Using an entry rejects private fields swapped from another ID");
            vault.Lock();
            vault.UnlockWithPin("532177", ticket);
            check(vault.Document!.Items[0].Field("text") == canary + "-value", "PIN unlock also leaves unrelated private records sealed");
            package.Data = envelope.Data;
            var dest = directory("damaged-record-restore");
            reject(() => VaultStore.RestorePackage(package, recovery, password, dest, device), "Full restore verifies every private record");
            check(!Directory.Exists(dest), "Invalid inner records fail restore before any destination writes");
        }
        finally { CryptographicOperations.ZeroMemory(rootKey); CryptographicOperations.ZeroMemory(recoveryBytes); }
    }

    private static void TestBackups(VaultStore vault, string password, Action<bool, string> check, Action<Action, string> reject)
    {
        // NIST ACVP ML-KEM-keyGen-FIPS203 internalProjection.json, group 3, case 51.
        var vector = Convert.FromHexString("F3A706FAF090C03DB506863AB0B20BD8A1627956318E88C67EB875E8E7266009" +
            "35D2BC43DD1CC879F765BF2A0C5E297889DDE910E57E2BB0EAE417B90AB7A275");
        var pair = MLKemPrivateKeyParameters.FromSeed(MLKemParameters.ml_kem_1024, vector);
        check(Convert.ToHexString(SHA256.HashData(pair.GetPublicKeyEncoded())) == "B78619E4FCEEEB86DEE3FEDB945ECA6DA61DAE312771EF8FA871951D391BD7B6",
            "ML-KEM-1024 seed encoding matches NIST ACVP key generation case 51");
        var archive = Codec.Decode<BackupArchive>(Backups.Create(vault));
        var next = Codec.Decode<BackupArchive>(Backups.Create(vault));
        check(!archive.WrappedKey.SequenceEqual(next.WrappedKey) && !archive.Archive.Nonce.SequenceEqual(next.Archive.Nonce),
            "Repeated backups encapsulate fresh keys and use fresh AES-GCM nonces");
        var package = Backups.Open(Codec.Encode(archive), password);
        var bytes = Encoding.UTF8.GetBytes(password);
        using var kdf = new Argon2id(bytes) { MemorySize = 131072, Iterations = 3, DegreeOfParallelism = 1, Salt = archive.Capability.PasswordSalt };
        var passwordKey = kdf.GetBytes(32);
        try
        {
            if (MLKem.IsSupported)
            {
                var seed = Crypto.Open(passwordKey, archive.Capability.PrivateKey, archive.Format + "/private");
                try
                {
                    using var native = MLKem.ImportPrivateSeed(MLKemAlgorithm.MLKem1024, seed);
                    var shared = native.Decapsulate(archive.WrappedKey);
                    try { check(Codec.Decode<RecoveryPackage>(Crypto.Open(shared, archive.Archive, archive.Format + "/archive")).VaultId == vault.VaultId,
                        "Native .NET ML-KEM independently decapsulates a Sable backup"); }
                    finally { CryptographicOperations.ZeroMemory(shared); }
                }
                finally { CryptographicOperations.ZeroMemory(seed); }
            }
            const string old = "SableLatchBackup/2";
            using var rsa = RSA.Create(3072);
            var secret = rsa.ExportPkcs8PrivateKey();
            var key = Crypto.Random();
            try
            {
                var legacy = new BackupArchive { Format = old, Capability = new() { Format = old, PasswordSalt = archive.Capability.PasswordSalt,
                    PublicKey = rsa.ExportSubjectPublicKeyInfo(), PrivateKey = Crypto.Seal(passwordKey, secret, old + "/private") },
                    WrappedKey = rsa.Encrypt(key, RSAEncryptionPadding.OaepSHA256), Archive = Crypto.Seal(key, Codec.Encode(package), old + "/archive") };
                check(Backups.Open(Codec.Encode(legacy), password).VaultId == vault.VaultId, "RSA v2 backup with the 128 MiB profile remains readable");
            }
            finally { CryptographicOperations.ZeroMemory(secret); CryptographicOperations.ZeroMemory(key); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); CryptographicOperations.ZeroMemory(passwordKey); }
        archive.WrappedKey[0] ^= 1;
        reject(() => Backups.Open(Codec.Encode(archive), password), "Changing an ML-KEM encapsulation prevents backup authentication");
        next.Capability.PublicKey[0] ^= 1;
        reject(() => Backups.Open(Codec.Encode(next), password), "Replacing the public key in an ML-KEM backup fails verification");
    }
}
