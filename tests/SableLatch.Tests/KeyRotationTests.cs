using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SableLatch.Core;

internal static class KeyRotationTests
{
    public static void Run(Func<string, string> directory, IDeviceProtector device,
        Action<bool, string> check, Action<Action, string> reject)
    {
        const string password = "Synthetic-rotation-test-phrase";
        using var vault = new VaultStore(directory("key-rotation"), device);
        var oldRecovery = vault.Create(password);
        var image = Encoding.UTF8.GetBytes("rotation-attachment-canary");
        var blob = vault.SaveAttachment(image);
        vault.Mutate(d =>
        {
            d.QuickUnlock = PinConfiguration.Create("532177");
            d.Items.Add(new() { Label = "Desk", Attachments = [blob], Payload = JsonSerializer.SerializeToElement(new { text = "rotation-value" }) });
            d.Items.Add(new() { Label = "Copy", Attachments = [blob], Payload = JsonSerializer.SerializeToElement(new { text = "second-value" }) });
        });

        // An attacker keeps a copy of the vault from before the rotation and learns its recovery key.
        var stolen = Codec.Decode<VaultEnvelope>(File.ReadAllBytes(vault.FilePath));
        var stolenRecovery = Crypto.ParseRecoveryKey(oldRecovery);
        var stolenKey = Crypto.Open(stolenRecovery, stolen.RecoveryGate, $"SableLatch/1/{vault.VaultId:D}/recovery");
        using var ticket = vault.CreateQuickUnlockSession()!;
        var before = vault.Document!.Items[0];
        var attachments = Path.Combine(vault.DirectoryPath, "attachments");

        reject(() => vault.RotateRecoveryKey("not-the-vault-password"), "Replacing the recovery key requires the current password");
        var saved = File.ReadAllBytes(vault.FilePath);

        // Another writer changed the file: the commit must refuse and leave everything usable.
        File.WriteAllBytes(vault.FilePath, [.. saved, (byte)' ']);
        reject(() => vault.RotateRecoveryKey(password), "Rotation refuses a vault changed outside the app");
        File.WriteAllBytes(vault.FilePath, saved);
        check(Directory.GetFiles(attachments).Single() == Path.Combine(attachments, blob.ToString("N") + ".sableblob") &&
            vault.Document!.Items[0].Field("text") == "rotation-value" && vault.ReadAttachment(blob).SequenceEqual(image),
            "A failed rotation removes its new blobs and keeps the open vault usable");

        var newRecovery = vault.RotateRecoveryKey(password);
        var current = Codec.Decode<VaultEnvelope>(File.ReadAllBytes(vault.FilePath));
        reject(() => Crypto.Open(stolenKey, current.Data, $"SableLatch/1/{vault.VaultId:D}/data"),
            "The data key from an older copy cannot open the vault after rotation");
        var moved = vault.Document!.Items[0].Attachments.Single();
        var blobBytes = File.ReadAllBytes(Directory.GetFiles(attachments).Single());
        reject(() => Crypto.Open(stolenKey, Codec.Decode<SealedBox>(blobBytes), $"SableLatch/1/{vault.VaultId:D}/attachment/{moved:D}"),
            "The data key from an older copy cannot open attachments after rotation");
        check(moved != blob && vault.Document.Items[1].Attachments.Single() == moved && vault.ReadAttachment(moved).SequenceEqual(image),
            "Rotation re-encrypts a shared attachment once and removes the old blob");
        check(vault.Document.Items[0].Field("text") == "rotation-value" && vault.Document.Items[1].Field("text") == "second-value",
            "Entries stay readable in the session that rotated the key");
        reject(() => before.Field("text"), "Entry references from before the rotation lose access");
        vault.Mutate(d => d.Items[0].Label = "After rotation");

        // Splicing the old gates into the new file must not restore old access.
        var spliced = Codec.Decode<VaultEnvelope>(File.ReadAllBytes(vault.FilePath));
        spliced.RecoveryGate = stolen.RecoveryGate; spliced.DeviceGate = stolen.DeviceGate; spliced.PasswordSalt = stolen.PasswordSalt;
        var splicedDirectory = directory("spliced"); Directory.CreateDirectory(splicedDirectory);
        using (var forged = new VaultStore(splicedDirectory, device))
        {
            File.WriteAllBytes(forged.FilePath, Codec.Encode(spliced));
            reject(() => forged.Unlock(password), "Old password gates cannot be spliced into a rotated vault");
            reject(() => forged.Recover(oldRecovery, password), "Old recovery gates cannot be spliced into a rotated vault");
        }

        vault.Lock();
        reject(() => vault.UnlockWithPin("532177", ticket), "A PIN ticket from before the rotation is rejected");
        vault.Unlock(password);
        check(vault.Document!.Items[0].Label == "After rotation" && vault.Document.Items[0].Field("text") == "rotation-value" &&
            vault.ReadAttachment(vault.Document.Items[0].Attachments.Single()).SequenceEqual(image), "The same password reopens the rotated vault");
        using (var renewed = vault.CreateQuickUnlockSession()!)
        {
            vault.Lock(); vault.UnlockWithPin("532177", renewed);
            check(vault.Document!.Items[1].Field("text") == "second-value", "A new PIN ticket works after rotation");
        }
        vault.Lock();
        reject(() => vault.Recover(oldRecovery, password), "The replaced recovery key is rejected");
        vault.Recover(newRecovery, "Another-synthetic-rotation-phrase");
        check(vault.Document!.Items[0].Field("text") == "rotation-value", "The new recovery key opens the rotated vault");
        CryptographicOperations.ZeroMemory(stolenKey); CryptographicOperations.ZeroMemory(stolenRecovery);

        const string previous = "Another-synthetic-rotation-phrase", revised = "Second-synthetic-rotation-phrase";
        var snapshot = File.ReadAllBytes(vault.FilePath);
        reject(() => vault.RotateRecoveryKey(previous, "short"), "Invalid new password cannot trigger combined rotation");
        reject(() => vault.RotateRecoveryKey(previous, previous), "Combined rotation requires a different password");
        reject(() => vault.RotateRecoveryKey("invalid-current-phrase", revised), "Combined rotation requires the correct current password");
        check(snapshot.SequenceEqual(File.ReadAllBytes(vault.FilePath)), "Rejected combined rotation leaves the file alone");
        var combined = vault.RotateRecoveryKey(previous, revised);
        vault.Lock();
        reject(() => vault.Unlock(previous), "Combined rotation retires the previous password");
        reject(() => vault.Recover(newRecovery, revised), "Combined rotation retires the previous recovery key");
        vault.Unlock(revised);
        check(vault.ReadAttachment(vault.Document!.Items[0].Attachments.Single()).SequenceEqual(image), "Combined rotation keeps the shared attachment");
        vault.Lock();
        vault.Recover(combined, "Third-synthetic-rotation-phrase");
        check(vault.Document!.Items[1].Field("text") == "second-value", "Combined rotation issues a working recovery key");

        foreach (var weak in new[] { "aaaaaaaaaaaaaaaa", "abababababababab", "abcabcabcabcabc", "123456789012345", "password1234", "Welcome2026!", "qwertyuiop12", "Administrator123", "PasswordPassword", "abcdefghijklmno", "password123456789", "🙂🙂🙂🙂🙂🙂🙂🙂", "rT#1@f5pzWT$9z" })
            reject(() => Crypto.RequirePassword(weak), "Predictable new password rejected: " + weak);
        foreach (var fine in new[] { "cedar marsh orbit stove", "tR7#vq2LmZ9xA9!", "my password is a marmalade kite", "пароль из восьми случайных слов" })
        {
            Crypto.RequirePassword(fine); check(true, "Reasonable passphrase accepted: " + fine);
        }
        foreach (var weak in new[] { "0000", "000000", "1234", "987654", "81943", "121212", "234567", "789012", "123123" }) reject(() => PinConfiguration.Create(weak), "Short or predictable new PIN rejected: " + weak);
        PinConfiguration.RequirePin("1234"); check(true, "An existing sequential PIN still opens its session");

        var app = Path.Combine(Path.GetTempPath(), "Sable");
        var outside = directory("external-keys"); Directory.CreateDirectory(outside);
        var keyFile = Path.Combine(outside, "key.txt");
        reject(() => PortableData.SaveRecoveryKey(keyFile + ".cmd", "fixture", app), "Refuse non-text recovery exports");
        reject(() => PortableData.SaveRecoveryKey(keyFile, "fixture", outside), "Refuse recovery export into a protected folder");
        reject(() => PortableData.SaveRecoveryKey(keyFile, "fixture", Path.GetPathRoot(outside)!), "Protect the entire configured backup drive");
        PortableData.SaveRecoveryKey(keyFile, "fixture-one", app);
        reject(() => PortableData.SaveRecoveryKey(keyFile, "fixture-two", app), "A new recovery file cannot overwrite an older one");
        check(File.ReadAllText(keyFile).Contains("fixture-one"), "An existing recovery file remains intact");
        check(PortableData.IsInside(Path.Combine(app, "Sable-data", "key.txt"), app) && PortableData.IsInside(Path.Combine(app, "x", "..", "key.txt"), "", app + Path.DirectorySeparatorChar) &&
            !PortableData.IsInside(app + "-keys" + Path.DirectorySeparatorChar + "key.txt", app) && !PortableData.IsInside(Path.Combine(app, "..", "key.txt"), app),
            "Recovery-key location check covers nested, relative and similarly named folders");
    }
}
