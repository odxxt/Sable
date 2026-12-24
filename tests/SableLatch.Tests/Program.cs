using SableLatch.Core;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var results = new List<string>();
var root = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(Path.GetTempPath(), "SableLatch-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
void Check(bool condition, string name) { if (!condition) throw new Exception("FAIL: " + name); results.Add("PASS: " + name); Console.WriteLine(results[^1]); }
void Reject(Action action, string name) { try { action(); } catch { Check(true, name); return; } throw new Exception("FAIL: accepted " + name); }
string TestDir(string label) => Path.Combine(root, label + "-" + Guid.NewGuid().ToString("N"));
var device = new TestDevice(Crypto.Random()); var otherDevice = new TestDevice(Crypto.Random());
// Optional second argument: main, records or rotation. The groups are independent and can run side by side.
var group = args.Length > 1 ? args[1] : "all";
if (group is not ("all" or "main" or "records" or "rotation")) throw new ArgumentException("Unknown test group.");
if (group is "records" or "rotation") { RunGroups(); return; }
const string password = "A-long-local-test-passphrase";
const string newPassword = "A-new-local-test-passphrase";
var path = TestDir("vault"); using var vault = new VaultStore(path, device);
var timer = Stopwatch.StartNew(); var recovery = vault.Create(password); timer.Stop();
Console.WriteLine($"Initial key derivation + create: {timer.ElapsedMilliseconds} ms");
var initialEnvelope = Codec.Decode<VaultEnvelope>(File.ReadAllBytes(vault.FilePath));
Check(initialEnvelope.Format == "SableLatch/2", "New vaults use the current password profile");
Check(Crypto.ParseRecoveryKey(recovery).Length == 32, "Recovery key has 256 bits and passes checksum");
Reject(() => Crypto.ParseRecoveryKey(recovery[..^1] + (recovery[^1] == '0' ? '1' : '0')), "Recovery typo rejected");
var itemId = Guid.NewGuid(); var folderId = Guid.NewGuid(); var blob = vault.SaveAttachment(Encoding.UTF8.GetBytes("image-payload-canary-19a3"));
vault.Mutate(d =>
{
    d.Folders.Add(new() { Id = folderId, Name = "Private folder canary" });
    d.Items.Add(new() { Id = itemId, ContentType = "example.screenshot", ContentVersion = 7, FolderId = folderId, Label = "Unique-label-canary-29f1", IsSensitive = true, Payload = JsonSerializer.SerializeToElement(new { custom = new { width = 700, metadata = "payload-canary-915f" } }), Attachments = [blob] });
});
Check(!File.ReadAllText(vault.FilePath).Contains("canary", StringComparison.Ordinal), "Labels, folders and custom payload encrypted at rest");
Check(!Directory.GetFiles(Path.Combine(path,"attachments")).Any(p => File.ReadAllText(p).Contains("image-payload-canary")), "Attachment encrypted at rest");
vault.Lock(); Check(vault.Document is null && !vault.IsUnlocked, "Lock releases decrypted document and key");
Reject(() => vault.ReadAttachment(blob), "Attachment access rejected while locked");
Reject(() => vault.Unlock("incorrect-passphrase"), "Incorrect password rejected");
Check(!vault.IsUnlocked, "Failed password never opens a session");
vault.Unlock(password); Check(vault.Document!.Items.Single().ContentType == "example.screenshot", "Unknown content type survives save and unlock");
Check(vault.Document.Items.Single().ContentVersion == 7 && vault.Document.Items.Single().Payload.GetProperty("custom").GetProperty("width").GetInt32() == 700, "Plugin-owned schema and nested payload preserved");
Check(Encoding.UTF8.GetString(vault.ReadAttachment(blob)) == "image-payload-canary-19a3", "Encrypted attachment round trip");
var extensionRegistry = ContentRegistry.BuiltIns(); extensionRegistry.Register(new SableLatch.Examples.ScreenshotProvider(vault));
var imageCopy = extensionRegistry.Find("example.screenshot")!.Copy(vault.Document.Items.Single(), "Copy");
Check(imageCopy.MediaType == "image/png" && imageCopy.Sensitive && Encoding.UTF8.GetString(imageCopy.Data) == "image-payload-canary-19a3", "New screenshot provider registers and copies encrypted attachment without changing vault code");
using (var foreign = new VaultStore(path, otherDevice))
{
    Reject(() => foreign.Unlock(password), "Copied vault cannot unlock with password on another device");
    foreign.Recover(recovery, newPassword);
    Check(foreign.Document!.Items.Count == 1, "Recovery key alone transfers vault and resets password");
    foreign.Lock(); foreign.Unlock(newPassword); Check(foreign.IsUnlocked, "Recovered vault binds to destination device");
}
Reject(() => vault.Mutate(d => d.Items[0].Label = "Overwrite"), "External vault change cannot be silently overwritten");
vault.Lock(); vault.Recover(recovery, password);
vault.ChangePassword(newPassword); vault.Lock(); Reject(() => vault.Unlock(password), "Old password rejected after change"); vault.Unlock(newPassword);
var priorRecovery = recovery; recovery = vault.RotateRecoveryKey(newPassword);
blob = vault.Document!.Items[0].Attachments.Single();
using (var recoveryTest = new VaultStore(path, device)) Reject(() => recoveryTest.Recover(priorRecovery, password), "Old recovery key rejected by current vault after rotation");
var backupPassword = "A-separate-backup-passphrase";
vault.Mutate(d => d.Backup = Backups.Configure(backupPassword));
var backup = Backups.Create(vault);
Check(Codec.Decode<BackupArchive>(backup).Format == "SableBackup/3", "New backup password enrollments use ML-KEM-1024");
Check(!Encoding.UTF8.GetString(backup).Contains("canary"), "Backup does not expose plaintext entry data");
Reject(() => Backups.Open(backup, "wrong-backup-passphrase"), "Backup cannot be opened with wrong password");
var package = Backups.Open(backup, backupPassword);
var legacyBackupSalt = Crypto.Random(16);
var legacyBackupKey = Crypto.Derive(backupPassword, legacyBackupSalt);
var legacyBackupArchiveKey = Crypto.Random();
try
{
    using var rsa = RSA.Create(3072);
    var privateBytes = rsa.ExportPkcs8PrivateKey();
    try
    {
        // Original archives had no format marker inside the backup capability.
        var legacyBackup = Codec.Encode(new
        {
            Format = "SableLatchBackup/1",
            Capability = new
            {
                PasswordSalt = legacyBackupSalt,
                PublicKey = rsa.ExportSubjectPublicKeyInfo(),
                PrivateKey = Crypto.Seal(legacyBackupKey, privateBytes, "SableLatchBackup/1/private")
            },
            WrappedKey = rsa.Encrypt(legacyBackupArchiveKey, RSAEncryptionPadding.OaepSHA256),
            Archive = Crypto.Seal(legacyBackupArchiveKey, Codec.Encode(package), "SableLatchBackup/1/archive")
        });
        Check(Backups.Open(legacyBackup, backupPassword).VaultId == vault.VaultId,
            "Original backups open without a capability format marker");
        var currentCapability = vault.Document!.Backup;
        var legacyCapability = Codec.Decode<BackupArchive>(legacyBackup).Capability;
        vault.Mutate(d => d.Backup = legacyCapability);
        var unattendedLegacy = Backups.Create(vault);
        Check(Codec.Decode<BackupArchive>(unattendedLegacy).Format == "SableLatchBackup/1" &&
              Backups.Open(unattendedLegacy, backupPassword).VaultId == vault.VaultId,
            "Existing backup configurations keep working until their password is reset");
        vault.Mutate(d => d.Backup = currentCapability);
    }
    finally { CryptographicOperations.ZeroMemory(privateBytes); }
}
finally
{
    CryptographicOperations.ZeroMemory(legacyBackupKey);
    CryptographicOperations.ZeroMemory(legacyBackupArchiveKey);
}
Reject(() => VaultStore.RestorePackage(package, priorRecovery, password, TestDir("bad-recovery"), otherDevice), "Backup password alone does not restore without correct recovery key");
var restored = TestDir("restored"); VaultStore.RestorePackage(package, recovery, password, restored, otherDevice);
using (var store = new VaultStore(restored, otherDevice)) { store.Unlock(password); Check(store.Document!.Items.Single().Attachments.Single() == blob && Encoding.UTF8.GetString(store.ReadAttachment(blob)).Contains("canary"), "Backup restores entries and attachments with both credentials"); }
Reject(() => VaultStore.RestorePackage(package, recovery, password, restored, otherDevice), "Restore refuses to overwrite an existing destination");
var corrupted = Codec.Decode<VaultEnvelope>(File.ReadAllBytes(vault.FilePath)); corrupted.Data.Ciphertext[0] ^= 1;
var corruptDir = TestDir("corrupt"); Directory.CreateDirectory(corruptDir); File.WriteAllBytes(Path.Combine(corruptDir, "vault.sable"), Codec.Encode(corrupted));
using (var store = new VaultStore(corruptDir, device)) Reject(() => store.Unlock(newPassword), "Tampered vault ciphertext rejected");
using (var legacyVault = new VaultStore(TestDir("legacy-vault"), device))
{
    Directory.CreateDirectory(legacyVault.DirectoryPath);
    var salt = Crypto.Random(16);
    var dataKey = Crypto.Random();
    const string legacyPassword = "password1234";
    var legacyKey = Crypto.Derive(legacyPassword, salt);
    var recoveryKey = Crypto.ParseRecoveryKey(Crypto.NewRecoveryKey());
    var id = Guid.NewGuid();
    try
    {
        var original = new VaultEnvelope
        {
            Format = "SableLatch/1", VaultId = id, PasswordSalt = salt,
            DeviceGate = device.Protect(Codec.Encode(Crypto.Seal(legacyKey, dataKey, $"SableLatch/1/{id:D}/password"))),
            RecoveryGate = Crypto.Seal(recoveryKey, dataKey, $"SableLatch/1/{id:D}/recovery"),
            Data = Crypto.Seal(dataKey, Codec.Encode(new VaultDocument { Items = [new VaultItem { ContentType = "sable.text", Payload = JsonSerializer.SerializeToElement(new { text = "legacy-record-canary" }) }] }), $"SableLatch/1/{id:D}/data")
        };
        var originalBytes = Codec.Encode(original);
        File.WriteAllBytes(legacyVault.FilePath, originalBytes);
        legacyVault.Unlock(legacyPassword);
        legacyVault.VerifyPassword(legacyPassword);
        Check(legacyVault.IsUnlocked, "Existing 12-character passwords still unlock and verify");
        Check(legacyVault.Document!.Items.Single().ContentType == "sable.secret" && legacyVault.Document.Items.Single().Field("text") == "legacy-record-canary",
            "A legacy text entry keeps its original private value during migration");
        Check(File.ReadAllBytes(legacyVault.FilePath).SequenceEqual(originalBytes), "Opening an original vault does not rewrite it");
        legacyVault.RotateRecoveryKey(legacyPassword);
        legacyVault.Lock();
        legacyVault.Unlock(legacyPassword);
        Check(!legacyVault.UsesLegacyPasswordProfile && legacyVault.Document!.Items.Single().Field("text") == "legacy-record-canary",
            "Recovery rotation upgrades the legacy profile while retaining the existing shorter password");
        legacyVault.Lock();
        File.WriteAllBytes(legacyVault.FilePath, originalBytes);
        legacyVault.Unlock(legacyPassword);
        legacyVault.ChangePassword(newPassword);
        var upgraded = Codec.Decode<VaultEnvelope>(File.ReadAllBytes(legacyVault.FilePath));
        Check(upgraded.Format == "SableLatch/2" && !upgraded.PasswordSalt.SequenceEqual(salt),
            "Changing an original vault password upgrades the profile and salt");
        legacyVault.Lock();
        legacyVault.Unlock(newPassword);
        Check(legacyVault.IsUnlocked && legacyVault.VaultId == id, "Upgraded vault reopens with the new password");
        Check(legacyVault.Document!.Items.Single().Field("text") == "legacy-record-canary",
            "An upgraded legacy entry reopens on demand after restart");
        legacyVault.Lock();
        upgraded.Format = "SableLatch/1";
        File.WriteAllBytes(legacyVault.FilePath, Codec.Encode(upgraded));
        Reject(() => legacyVault.Unlock(newPassword), "Changing the vault format marker cannot downgrade its password gate");
    }
    finally
    {
        CryptographicOperations.ZeroMemory(legacyKey);
        CryptographicOperations.ZeroMemory(dataKey);
        CryptographicOperations.ZeroMemory(recoveryKey);
    }
}
var backupCorrupt = Codec.Decode<BackupArchive>(backup); backupCorrupt.Archive.Tag[0] ^= 1; Reject(() => Backups.Open(Codec.Encode(backupCorrupt), backupPassword), "Tampered backup rejected");
var attachmentPath = Directory.GetFiles(Path.Combine(path,"attachments")).Single(); var attachmentOriginal = File.ReadAllBytes(attachmentPath); var badAttachment = Codec.Decode<SealedBox>(attachmentOriginal); badAttachment.Tag[0] ^= 1; File.WriteAllBytes(attachmentPath, Codec.Encode(badAttachment)); Reject(() => vault.ReadAttachment(blob), "Tampered attachment rejected"); File.WriteAllBytes(attachmentPath, attachmentOriginal);
var now = DateTimeOffset.UtcNow; var doc = new VaultDocument();
var active = new VaultItem { Label = "Active forever", IsSensitive = true }; var trash = new VaultItem { Label = "Deleted", IsSensitive = true, DeletedAt = now.AddDays(-8) }; var recent = new VaultItem { DeletedAt = now.AddDays(-2) };
doc.Items.AddRange([active, trash, recent]); Check(ItemOperations.ExpireTrash(doc, now) == 1 && doc.Items.Contains(active) && doc.Items.Contains(recent), "Seven-day expiry affects only old trashed entries");
ItemOperations.Delete(doc, active.Id, now); Check(active.DeletedAt == now, "Secrets go to encrypted Trash by default");
var ordinary = new VaultItem { ContentType = "example.note", IsSensitive = false }; doc.Items.Add(ordinary); ItemOperations.Delete(doc, ordinary.Id, now); Check(!doc.Items.Contains(ordinary), "Non-sensitive module entries delete permanently by default");
doc.Settings.ExpireTrash = false; Check(ItemOperations.ExpireTrash(doc, now.AddYears(1)) == 0, "Trash cleanup can be disabled");
var login = new VaultItem { ContentType = "sable.login", IsSensitive = true, Label = "Account", Payload = JsonSerializer.SerializeToElement(new { username = "my-user", password = "needle-secret" }) }; doc.Items.Add(login);
Check(!ItemOperations.Search(doc, "needle-secret").Any(), "Search excludes secret values");
var providers = ContentRegistry.BuiltIns(); var provider = providers.Find("sable.login")!;
var userCopy = provider.Copy(login, "Username"); var passCopy = provider.Copy(login, "Password");
Check(userCopy.KeepPanelOpen && !userCopy.Sensitive && Encoding.UTF8.GetString(userCopy.Data) == "my-user", "Username copies its actual value and keeps panel open");
Check(!passCopy.KeepPanelOpen && passCopy.Sensitive && Encoding.UTF8.GetString(passCopy.Data) == "needle-secret", "Password copies secret value and completes login flow");
var formatted = new VaultItem { ContentType = "sable.text", Payload = JsonSerializer.SerializeToElement(new { text = "Hello", html = "<b>Hello</b>" }) };
var formattedCopy = providers.Find("sable.text")!.Copy(Codec.Clone(formatted), "Copy");
var formattedPayload = Codec.Decode<FormattedTextValue>(formattedCopy.Data);
Check(formattedCopy.MediaType == "application/x-sable-formatted-text" && formattedPayload.Text == "Hello" && formattedPayload.Html == "<b>Hello</b>", "Text preserves both formatted and plain representations through serialization");
Check(providers.Find("sable.secret")!.Copy(formatted, "Copy") is { MediaType: "application/x-sable-formatted-text", Sensitive: true }, "Secret provider preserves formatting with sensitive clipboard protection");
Check(providers.All.Select(p => p.Descriptor.Id).SequenceEqual(new[] { "sable.secret", "sable.login", "sable.shortcut" }), "Secret, Login and Shortcut are exposed as built-in choices");
Check(new VaultItem() is { ContentType: "sable.secret", IsSensitive: true }, "New entries default to protected secrets");
var legacyItem = new VaultItem { ContentType = "sable.text", Label = "", IsSensitive = false, Payload = formatted.Payload, CreatedAt = now.AddDays(-4), Order = 7 };
var legacyId = legacyItem.Id; var legacyPayload = legacyItem.Payload.GetRawText();
var legacyDoc = new VaultDocument { Items = [legacyItem] }; ItemOperations.UpgradeTextEntries(legacyDoc);
Check(legacyItem.ContentType == "sable.secret" && legacyItem.IsSensitive && legacyItem.Label == "Saved secret" && legacyItem.Id == legacyId && legacyItem.Payload.GetRawText() == legacyPayload && legacyItem.CreatedAt == now.AddDays(-4) && legacyItem.Order == 7, "Legacy text upgrade preserves identity, formatted payload, timestamp and order without exposing its value in a label");
ItemOperations.UpgradeTextEntries(legacyDoc); Check(!ItemOperations.Search(legacyDoc, "Hello").Any(), "Repeated upgrade is safe and former text values are excluded from search");
Check(providers.Find("sable.text")!.Copy(new() { Payload = JsonSerializer.SerializeToElement(new { text = "Legacy text" }) }, "Copy").MediaType == "text/plain", "Existing plain-text entries keep their original clipboard representation");
var clock = new TestClock(); var policy = new SessionPolicy(clock); policy.Unlock(); clock.Advance(TimeSpan.FromMinutes(61)); Check(policy.Expired(60), "Session expires after configured duration"); policy.IsPinned = true; Check(!policy.Expired(60), "Pin suspends time-based locking"); policy.IsPinned = false; Check(policy.Expired(60), "Unpin applies overdue timeout immediately"); policy.IsPinned = true; policy.SystemLocked(); Check(!policy.IsUnlocked, "System lock overrides pin");
var modeClock = new TestClock(); var modes = new SessionPolicy(modeClock); modes.Unlock();
Check(modes.Mode == PanelMode.Tray && !modes.KeepsPanelOpen && !modes.NeedsTopmost(false), "Panel starts in tray mode");
Check(modes.NeedsTopmost(true), "Tray login sequence can temporarily stay on top");
modes.CycleMode(); Check(modes.Mode == PanelMode.AlwaysOnTop && modes.KeepsPanelOpen && modes.NeedsTopmost(false), "First cycle keeps the panel open and always on top");
modeClock.Advance(TimeSpan.FromMinutes(61)); Check(!modes.Expired(60), "Always-on-top mode pauses timeout enforcement");
modes.CycleMode(); Check(modes.Mode == PanelMode.Window && modes.KeepsPanelOpen && !modes.NeedsTopmost(false) && !modes.NeedsTopmost(true), "Normal window stays open but never adopts temporary login topmost");
Check(modes.Expired(60), "Normal window immediately enforces an overdue session without resetting its clock");
modes.Unlock(); modeClock.Advance(TimeSpan.FromMinutes(59)); Check(!modes.Expired(60), "Normal window retains its configured session duration");
modeClock.Advance(TimeSpan.FromMinutes(1)); Check(modes.Expired(60), "Normal window expires at the configured deadline");
modes.CycleMode(); Check(modes.Mode == PanelMode.Tray && !modes.KeepsPanelOpen && modes.Expired(60), "Third cycle returns to tray mode without extending the session");
foreach (var mode in Enum.GetValues<PanelMode>()) { modes.Mode = mode; modes.Unlock(); modes.SystemLocked(); Check(!modes.IsUnlocked, "Windows lock overrides " + mode + " mode"); }
var badFolders = new VaultDocument(); var a = new VaultFolder(); var b = new VaultFolder { ParentId = a.Id }; a.ParentId = b.Id; badFolders.Folders.AddRange([a,b]); Reject(badFolders.Validate, "Folder cycles rejected");
var oldCount = vault.Document!.Items.Count; Reject(() => vault.Mutate(d => d.Items.Add(new() { FolderId = Guid.NewGuid() })), "Invalid mutation rejected before disk write"); Check(vault.Document.Items.Count == oldCount, "Failed mutation leaves active document unchanged");
var backupFolder = TestDir("backups"); Backups.Save(vault, backupFolder, 2); Backups.Save(vault, backupFolder, 2); Backups.Save(vault, backupFolder, 2); Check(Directory.GetFiles(backupFolder).Length == 2, "Backup retention keeps configured number for this vault");
Reject(() => PinConfiguration.Create("123"), "Short PIN rejected");
Reject(() => PinConfiguration.Create("12345a"), "Non-digit PIN rejected");
Reject(() => PinConfiguration.Create("1234567890123"), "Oversized PIN rejected");
Check(vault.CreateQuickUnlockSession() is null, "No quick-unlock ticket without PIN enrollment");
vault.Mutate(d => d.QuickUnlock = PinConfiguration.Create("803194"));
var verifier = Convert.ToBase64String(vault.Document!.QuickUnlock!.Verifier);
Check(!File.ReadAllText(vault.FilePath).Contains(verifier) && !File.ReadAllText(vault.FilePath).Contains("803194"), "PIN and verifier never stored outside vault encryption");
using var ticket = vault.CreateQuickUnlockSession()!;
vault.Lock();
Reject(() => vault.UnlockWithPin("803195", ticket), "Incorrect PIN does not unlock the vault");
Check(!vault.IsUnlocked && vault.Document is null, "Failed PIN leaves no decrypted document");
vault.UnlockWithPin("803194", ticket);
Check(vault.IsUnlocked && vault.Document!.Items.Count == oldCount, "Correct PIN restores encrypted vault during the same process session");
Reject(() => vault.VerifyPassword("803194"), "PIN cannot authorize password-protected security actions");
vault.Lock();
for (var attempt = 0; attempt < 5; attempt++) Reject(() => vault.UnlockWithPin("000000", ticket), $"Wrong PIN attempt {attempt + 1} rejected");
Check(!ticket.Available, "Five incorrect PINs destroy the process ticket");
Reject(() => vault.UnlockWithPin("803194", ticket), "Correct PIN cannot reopen an exhausted ticket");
vault.Unlock(newPassword);
using var changedPinTicket = vault.CreateQuickUnlockSession()!;
vault.Mutate(d => d.QuickUnlock = PinConfiguration.Create("629017")); vault.Lock();
Reject(() => vault.UnlockWithPin("803194", changedPinTicket), "Changing PIN invalidates an old configuration ticket");
Check(!vault.IsUnlocked, "Rejected stale configuration does not leave vault open");
vault.Unlock(newPassword);
using var changedPasswordTicket = vault.CreateQuickUnlockSession()!;
vault.ChangePassword(password); vault.Lock();
Reject(() => vault.UnlockWithPin("629017", changedPasswordTicket), "Changing the full password retires old process tickets");
vault.Unlock(password);
using var disposedTicket = vault.CreateQuickUnlockSession()!; disposedTicket.Dispose(); vault.Lock();
Reject(() => vault.UnlockWithPin("629017", disposedTicket), "Disposed session cannot be reopened by PIN");
Reject(() => vault.CreateQuickUnlockSession(), "Locked vault cannot mint new PIN sessions");
vault.Unlock(password);
Check(vault.Document!.QuickUnlock is not null, "Existing PIN enrollment survives a full-password restart");
var legacyPinSalt = Crypto.Random(16);
vault.Mutate(d => d.QuickUnlock = new PinConfiguration { Salt = legacyPinSalt, Verifier = Crypto.Derive("6290", legacyPinSalt) });
using var shortTicket = vault.CreateQuickUnlockSession()!; vault.Lock(); vault.UnlockWithPin("6290", shortTicket);
Check(vault.IsUnlocked && shortTicket.AttemptsRemaining == 5, "Four-digit PIN unlocks with a fresh five-attempt budget");
vault.Lock();
for (var attempt = 1; attempt <= 5; attempt++)
{
    Reject(() => vault.UnlockWithPin("0000", shortTicket), $"Four-digit PIN failure {attempt} rejected");
    Check(shortTicket.AttemptsRemaining == 5 - attempt, $"PIN budget reports {5 - attempt} remaining");
}
Reject(() => vault.UnlockWithPin("6290", shortTicket), "Correct four-digit PIN cannot bypass five-attempt exhaustion");
vault.Unlock(password);
var journal = new AuditJournal(TestDir("audit"), device);
for (var i = 0; i < AuditJournal.Capacity + 4; i++) journal.Record(AuditEvent.Started, now.AddSeconds(i));
Check(journal.Read().Count == AuditJournal.Capacity && journal.Read()[0].At == now.AddSeconds(4), "Audit retention is capped at 256 records");
Check(new FileInfo(journal.FilePath).Length < 128 * 1024, "Audit file remains within its small size bound");
Reject(() => new AuditJournal(Path.GetDirectoryName(journal.FilePath)!, otherDevice).Read(), "Protected audit history cannot be read with a foreign device protector");
var protectedHistory = File.ReadAllBytes(journal.FilePath);
Check(!Encoding.UTF8.GetString(protectedHistory).Contains(now.AddSeconds(4).ToString("yyyy-MM-dd")), "Audit timestamps are encrypted at rest");
Reject(() => journal.Record((AuditEvent)999), "Audit accepts only fixed event codes");
var legacy = new VaultItem { Label = "Legacy" }; var edited = Codec.Clone(legacy); EntryMetadata.MarkSaved(edited, legacy, now);
Check(edited.CreatedAt is null && edited.UpdatedAt == now, "Editing a legacy entry does not invent a creation date");
var tracked = new VaultItem { Label = "<script>alert('label')</script>", IsSensitive = true, ContentType = "sable.login", Payload = JsonSerializer.SerializeToElement(new { username = "username-canary-43", password = "secret-canary-74" }) };
EntryMetadata.MarkSaved(tracked, null, now); var later = Codec.Clone(tracked); EntryMetadata.MarkSaved(later, tracked, now.AddMinutes(1));
Check(later.CreatedAt == now && later.UpdatedAt == now.AddMinutes(1), "Metadata preserves creation time across edits");
var report = AuditReport.Build(new VaultDocument { Items = [later] }, journal.Read());
Check(report.Contains("&lt;script&gt;") && !report.Contains("<script>"), "HTML audit escapes user labels");
Check(!report.Contains("username-canary-43") && !report.Contains("secret-canary-74"), "HTML audit excludes username and secret values");
Check(report.Contains("default-src 'none'") && !report.Contains("<script"), "Audit report is static and blocks external resources");
var damagedHistory = protectedHistory.ToArray(); damagedHistory[^2] ^= 1; File.WriteAllBytes(journal.FilePath, damagedHistory);
Reject(() => journal.Record(AuditEvent.Started), "Unreadable audit history is not silently replaced");
Check(File.ReadAllBytes(journal.FilePath).SequenceEqual(damagedHistory), "Failed audit append preserves the previous file");
const string exportPassword = "Independent-export-passphrase-2026";
vault.Mutate(d => d.Folders.First().Icon = "star");
Reject(() => Transfers.Create(vault, exportPassword, "6290"), "An unlocked session and its valid PIN cannot authorize bulk export");
Reject(() => Transfers.Create(vault, exportPassword, password, new CancellationToken(true)), "A cancelled session cannot start a bulk export");
var exported = Transfers.Create(vault, exportPassword, password);
var exportedAgain = Transfers.Create(vault, exportPassword, password);
Check(!exported.SequenceEqual(exportedAgain), "Repeated exports are independently randomized");
var exportEnvelope = Codec.Decode<TransferArchive>(exported);
var secondEnvelope = Codec.Decode<TransferArchive>(exportedAgain);
Check(exportEnvelope.Format == "SableLatchExport/2", "New exports use the current password profile");
Check(!exportEnvelope.Salt.SequenceEqual(secondEnvelope.Salt) && exportEnvelope.Salt.Length == 16, "Every export has its own 128-bit salt");
Check(!exportEnvelope.Data.Nonce.SequenceEqual(secondEnvelope.Data.Nonce), "Every export has a fresh AES-GCM nonce");
Check(!Encoding.UTF8.GetString(exported).Contains("canary") && !Encoding.UTF8.GetString(exported).Contains(recovery), "Export exposes neither entry data nor recovery key");
Reject(() => Transfers.Create(vault, "short", password), "Weak-length export passwords rejected");
Reject(() => Transfers.Open(exported, password), "App password cannot replace the export password");
Reject(() => Transfers.Open(exported, "wrong-export-password"), "Wrong export password rejected");
var tamperedExport = Codec.Clone(exportEnvelope); tamperedExport.Data.Tag[0] ^= 1;
Reject(() => Transfers.Open(Codec.Encode(tamperedExport), exportPassword), "Tampered export rejected before import");
tamperedExport = Codec.Clone(exportEnvelope); tamperedExport.Salt[0] ^= 1;
Reject(() => Transfers.Open(Codec.Encode(tamperedExport), exportPassword), "Tampered export salt rejected");
tamperedExport = Codec.Clone(exportEnvelope); tamperedExport.Format = "SableLatchExport/99";
Reject(() => Transfers.Open(Codec.Encode(tamperedExport), exportPassword), "Unknown export format rejected");
tamperedExport.Format = "SableLatchExport/1";
Reject(() => Transfers.Open(Codec.Encode(tamperedExport), exportPassword), "Changing the export format marker cannot downgrade its password gate");
var oldExportSalt = Crypto.Random(16);
var oldExportKey = Crypto.Derive(exportPassword, oldExportSalt);
try
{
    var oldExport = new TransferArchive
    {
        Format = "SableLatchExport/1", Salt = oldExportSalt,
        Data = Crypto.Seal(oldExportKey, Codec.Encode(new TransferContents()), "SableLatchExport/1/argon2id-m65536-t3-p1/aes256gcm")
    };
    using var legacyContents = Transfers.Open(Codec.Encode(oldExport), exportPassword);
    Check(legacyContents.Items.Count == 0, "Original exports still open with their original passphrase");
}
finally { CryptographicOperations.ZeroMemory(oldExportKey); }
using var transferred = Transfers.Open(exported, exportPassword);
Check(transferred.Items.Count == vault.Document!.Items.Count, "Export password alone opens all entries");
Check(transferred.Items.Single().ContentVersion == 7 && transferred.Items.Single().Payload.GetProperty("custom").GetProperty("width").GetInt32() == 700, "Export preserves unknown extension schemas");
Check(Encoding.UTF8.GetString(transferred.Attachments[blob]).Contains("canary"), "Export includes authenticated attachments");
Check(!Encoding.UTF8.GetString(Codec.Encode(transferred)).Contains("quickUnlock") && !Encoding.UTF8.GetString(Codec.Encode(transferred)).Contains("privateKey"), "Transfers omit PIN and backup credentials");
using var importedStore = new VaultStore(TestDir("imported"), otherDevice); var importedRecovery = importedStore.Create(newPassword);
importedStore.Mutate(d => { d.Items.Add(new() { Label = "Keep existing" }); d.QuickUnlock = PinConfiguration.Create("485193"); d.Settings.CompletedSetupSteps.Add("trash"); });
var originalPinId = importedStore.Document!.QuickUnlock!.Id;
Transfers.Import(importedStore, transferred);
Check(importedStore.Document!.Items.Count == transferred.Items.Count + 1 && importedStore.Document.Items.Any(i => i.Label == "Keep existing"), "Import adds entries without overwriting existing content");
Check(importedStore.Document.QuickUnlock!.Id == originalPinId, "Import preserves destination PIN configuration");
Check(importedStore.Document.Settings.CompletedSetupSteps.SequenceEqual(new[] { "trash" }), "Import preserves the destination setup checklist progress");
Check(importedStore.Document.Folders.Single().Icon == "star", "Folder customization survives encrypted export and import");
var importedItem = importedStore.Document.Items.Single(i => i.ContentType == "example.screenshot");
Check(importedItem.FolderId != folderId && importedStore.Document.Folders.Any(f => f.Id == importedItem.FolderId), "Imported folder references are remapped consistently");
Check(importedItem.Id != itemId && importedItem.Attachments.Single() != blob && Encoding.UTF8.GetString(importedStore.ReadAttachment(importedItem.Attachments.Single())).Contains("canary"), "Imported attachment references point to newly encrypted destination blobs");
Transfers.Import(importedStore, transferred); importedStore.Document.Validate();
Check(importedStore.Document.Items.Count == 3 && importedStore.Document.Folders.Count == 2, "Repeated import adds independent copies with valid identifiers");
importedStore.Lock(); importedStore.Unlock(newPassword);
Check(importedStore.Document!.Items.Count == 3, "Imported entries survive destination password lock and unlock");
importedStore.Lock(); importedStore.Recover(importedRecovery, newPassword);
Check(importedStore.IsUnlocked, "Destination recovery key still works after import");
var badContents = new TransferContents { Items = [new() { Attachments = [Guid.NewGuid()] }] };
var beforeBadImport = File.ReadAllBytes(importedStore.FilePath);
Reject(() => Transfers.Import(importedStore, badContents), "Missing transfer attachments rejected");
Check(File.ReadAllBytes(importedStore.FilePath).SequenceEqual(beforeBadImport), "Invalid import leaves the destination vault unchanged");
using var parallelTicket = vault.CreateQuickUnlockSession()!;
var rejectedParallel = 0;
Parallel.For(0, 12, _ => { using var attemptStore = new VaultStore(path, device); try { attemptStore.UnlockWithPin("0000", parallelTicket); } catch { Interlocked.Increment(ref rejectedParallel); } });
Check(rejectedParallel == 12 && parallelTicket.AttemptsRemaining == 0 && !parallelTicket.Available, "Concurrent PIN submissions cannot extend the five-attempt budget");
using (var attemptStore = new VaultStore(path, device)) Reject(() => attemptStore.UnlockWithPin("6290", parallelTicket), "Correct PIN cannot bypass concurrent attempt exhaustion");
var firstRunDir = TestDir("first-run-restore"); Directory.CreateDirectory(firstRunDir);
File.WriteAllText(Path.Combine(firstRunDir, ".session.lock"), "fixture lease");
using var firstRunStore = new VaultStore(firstRunDir, otherDevice);
firstRunStore.Restore(package, recovery, password);
Check(firstRunStore.IsUnlocked && firstRunStore.Document!.Items.Count == 1 && File.ReadAllText(Path.Combine(firstRunDir, ".session.lock")) == "fixture lease", "First-run restore works beside the app lease without moving folders");
Reject(() => firstRunStore.Restore(package, recovery, password), "First-run restore refuses to overwrite an existing vault");
using var advancedStore = new VaultStore(TestDir("advanced"), device);
advancedStore.Create(password);
const string actionCanary = "Write-Output 'action-script-canary-719c'";
advancedStore.Mutate(d => { d.Items.Add(new() { Label = "Advanced login", ContentType = "sable.login", IsSensitive = true, Payload = JsonSerializer.SerializeToElement(new { username = "user", password = "advanced-secret-canary" }), Advanced = new() { Color = "sage", Action = new() { Kind = "powershell", Label = "My script", Target = actionCanary, VerifyEachTime = false, CopyOnRun = true } } }); d.Settings.TaskbarMode = "never"; });
Check(!Encoding.UTF8.GetString(File.ReadAllBytes(advancedStore.FilePath)).Contains("action-script-canary") && !Encoding.UTF8.GetString(File.ReadAllBytes(advancedStore.FilePath)).Contains("advanced-secret-canary"), "Advanced action scripts and secret values are encrypted at rest");
advancedStore.Lock(); advancedStore.Unlock(password);
Check(advancedStore.Document!.Items.Single().Advanced!.Action!.Target == actionCanary && advancedStore.Document.Settings.TaskbarMode == "never", "Advanced action and taskbar preference survive encrypted reopen");
Check(advancedStore.Document.Items.Single().Field("password") == "advanced-secret-canary" && advancedStore.Document.Items.Single().IsSensitive, "Advanced options preserve login payload and sensitivity");
var advancedExport = Transfers.Create(advancedStore, exportPassword, password);
Check(!Encoding.UTF8.GetString(advancedExport).Contains(actionCanary), "Encrypted export conceals action scripts");
using var advancedTransfer = Transfers.Open(advancedExport, exportPassword);
Transfers.Import(importedStore, advancedTransfer);
Check(importedStore.Document!.Items.Single(i => i.Label == "Advanced login").Advanced is { Color: "sage", Action.Target: actionCanary }, "Advanced color and action survive encrypted export and additive import");
Check(!advancedStore.Document.Items.Single().Advanced!.Action!.VerifyEachTime, "Local per-action confirmation choice survives encrypted reopen");
Check(!importedStore.Document.Items.Single(i => i.Label == "Advanced login").Advanced!.Action!.VerifyEachTime, "Import preserves the separate Verify each time choice");
Check(!Codec.Decode<EntryAction>(Encoding.UTF8.GetBytes("{\"target\":\"legacy\"}")).VerifyEachTime, "Actions default to direct launch unless verification is selected");
var advancedId = advancedStore.Document.Items.Single().Id;
advancedStore.Mutate(d => ItemOperations.Delete(d, advancedId, DateTimeOffset.UtcNow));
Check(advancedStore.Document.Items.Single().DeletedAt is not null && advancedStore.Document.Items.Single().Advanced!.Action!.Target == actionCanary, "Advanced secrets use encrypted Trash without losing action configuration");
Reject(() => new EntryAction { Target = "bad\0command" }.Validate(), "Action metadata rejects embedded nulls");
Reject(() => new EntryAction { Target = new string('x', 16001) }.Validate(), "Action script size is bounded");
var futureEntry = Codec.Clone(new VaultItem { Advanced = new() { Color = "future-color", Action = new() { Kind = "future.handler", Target = "future-data" } } });
new VaultDocument { Items = [futureEntry] }.Validate();
Check(futureEntry.Advanced!.Action!.Kind == "future.handler", "Unknown action metadata survives without requiring an executable provider");
Check(Codec.Decode<VaultItem>(Encoding.UTF8.GetBytes("{\"label\":\"Legacy entry\"}")).Advanced is null && Codec.Decode<Preferences>(Encoding.UTF8.GetBytes("{}")).TaskbarMode == "pinned", "Older vaults default to ordinary entries and taskbar visibility only when pinned");
var consentPath = TestDir("consent"); var consents = new ActionApprovals(consentPath, device);
var consentAction = new EntryAction { Kind = "run", Target = "notepad fixture-secret-path-canary", Arguments = "", WorkingDirectory = "" }; var consentId = Guid.NewGuid();
Check(!consents.Contains(consentId, consentAction), "A new local action requires first-run review");
consents.Remember(consentId, consentAction);
Check(new ActionApprovals(consentPath, device).Contains(consentId, consentAction), "Local approval survives restarting on the same protected device");
Check(!Encoding.UTF8.GetString(File.ReadAllBytes(consents.FilePath)).Contains("fixture-secret-path-canary"), "Local approval file contains no plaintext action target");
Check(!new ActionApprovals(consentPath, otherDevice).Contains(consentId, consentAction), "Copied approvals cannot bypass review on another device");
Check(!consents.Contains(Guid.NewGuid(), consentAction), "Imported entries with new IDs cannot inherit local approval");
var changedAction = Codec.Clone(consentAction); changedAction.Target += " changed";
Check(!consents.Contains(consentId, changedAction), "Changed command requires a new review");
changedAction = Codec.Clone(consentAction); changedAction.Arguments = "--changed";
Check(!consents.Contains(consentId, changedAction), "Changed arguments invalidate local approval");
changedAction = Codec.Clone(consentAction); changedAction.WorkingDirectory = "C:\\Different";
Check(!consents.Contains(consentId, changedAction), "Changed starting folder invalidates local approval");
changedAction = Codec.Clone(consentAction); changedAction.VerifyEachTime = true;
Check(consents.Contains(consentId, changedAction), "Verify each time remains independent of first-run approval");
var consentBytes = File.ReadAllBytes(consents.FilePath); consentBytes[^3] ^= 1; File.WriteAllBytes(consents.FilePath, consentBytes);
Check(!consents.Contains(consentId, consentAction), "Tampered approvals fail closed and require review");
consents.Remember(consentId, consentAction);
Check(consents.Contains(consentId, consentAction), "Explicit review can replace a damaged or foreign approval file");
File.WriteAllBytes(consents.FilePath, new byte[300_001]);
Check(!consents.Contains(consentId, consentAction), "Oversized local approval files fail closed");
consents.Remember(advancedId, advancedStore.Document.Items.Single().Advanced!.Action!);
Check(!consents.Contains(importedStore.Document.Items.Single(i => i.Label == "Advanced login").Id, advancedStore.Document.Items.Single().Advanced!.Action!), "Actual additive import cannot inherit a source entry's approval");
Check(advancedStore.Document.Items.Single().Advanced!.Action!.CopyOnRun, "Run and copy mode survives encrypted save and reopen");
Check(importedStore.Document.Items.Single(i => i.Label == "Advanced login").Advanced!.Action!.CopyOnRun, "Encrypted export and import preserve Run and copy mode");
Check(!Codec.Decode<EntryAction>(Encoding.UTF8.GetBytes("{\"target\":\"legacy\"}")).CopyOnRun, "Older actions default to Run without copying");
var copyApproval = new ActionApprovals(TestDir("copy-consent"), device); copyApproval.Remember(consentId, consentAction);
var copyChanged = Codec.Clone(consentAction); copyChanged.CopyOnRun = true;
Check(!copyApproval.Contains(consentId, copyChanged), "Enabling secret copying requires new local execution consent");
var terminalChanged = Codec.Clone(consentAction); terminalChanged.KeepTerminalOpen = true;
Check(!copyApproval.Contains(consentId, terminalChanged), "Keeping a terminal open requires new local execution consent");
Check(!new Preferences().BackupEnabled && !Codec.Decode<Preferences>(Encoding.UTF8.GetBytes("{}")).BackupEnabled, "New and legacy vaults keep backups off by default");
Check(!Codec.Decode<Preferences>(Encoding.UTF8.GetBytes("{}")).FirstEntryTourPending, "Existing vault preferences do not start the first-entry guide");
Check(Codec.Decode<Preferences>(Codec.Encode(new Preferences { FirstEntryTourPending = true })).FirstEntryTourPending, "Pending first-entry guide survives preference serialization");
Check(!Codec.Decode<EntryAction>(Encoding.UTF8.GetBytes("{\"target\":\"legacy\"}")).KeepTerminalOpen, "Older actions retain automatic terminal closing");
const string multilineSecret = "line-one\nline-two\r\n\nlast-line";
advancedStore.Mutate(d => { d.Items.Single().Payload = JsonSerializer.SerializeToElement(new { username = "user", password = multilineSecret }); d.Items.Single().Advanced!.Action!.KeepTerminalOpen = true; });
advancedStore.Lock(); advancedStore.Unlock(password);
Check(advancedStore.Document!.Items.Single().Field("password") == multilineSecret && advancedStore.Document.Items.Single().Advanced!.Action!.KeepTerminalOpen, "Multiline secret and terminal option survive encrypted reopen exactly");
using var multilineTransfer = Transfers.Open(Transfers.Create(advancedStore, exportPassword, password), exportPassword);
Transfers.Import(importedStore, multilineTransfer);
Check(importedStore.Document!.Items.Any(i => i.Field("password") == multilineSecret && i.Advanced?.Action?.KeepTerminalOpen == true), "Multiline secrets and terminal options survive encrypted export and import");
ShortcutChecks.Run(Check, Reject);
var portableRoot = TestDir("portable-path"); Directory.CreateDirectory(portableRoot);
Check(PortableData.DefaultDirectory(portableRoot) == Path.Combine(portableRoot, "Sable-data"), "New Sable installations use the new data-folder name");
Directory.CreateDirectory(Path.Combine(portableRoot, "SableLatch-data"));
Check(PortableData.DefaultDirectory(portableRoot) == Path.Combine(portableRoot, "SableLatch-data"), "Sable detects the legacy data folder without moving its vault");
using (var shortcuts = new VaultStore(TestDir("shortcuts"), device))
{
    shortcuts.Create(password);
    shortcuts.Mutate(d => { d.Settings.Layout = "grid"; d.Items.Add(new VaultItem { ContentType = "sable.shortcut", Label = "Network tool", IsSensitive = false, Advanced = new() { Action = new() { Kind = "tcp", Target = "192.0.2.20:443", SuggestFromClipboard = true } } }); });
    Check(!Encoding.UTF8.GetString(File.ReadAllBytes(shortcuts.FilePath)).Contains("192.0.2.20"), "Shortcut destinations stay encrypted on disk");
    shortcuts.Lock(); shortcuts.Unlock(password);
    Check(shortcuts.Document!.Settings.Layout == "grid" && shortcuts.Document.Items.Single().Advanced!.Action!.SuggestFromClipboard, "Shortcut and grid state survive encrypted reopening");
}
ModuleChecks.Run(Check, Reject, root);
TypeChecks.Run(Check, Reject);
ClipboardDiagnosticChecks.Run(Check);
PlacementChecks.Run(Check);
OrganizationChecks.Run(Check, Reject);
var moduleConsentDirectory = TestDir("module-approvals"); Directory.CreateDirectory(moduleConsentDirectory);
var moduleConsent = new ModuleApprovals(moduleConsentDirectory, device);
var moduleDigest = new PuttyProfile("localhost", "test").Fingerprint("package", "executable", Guid.NewGuid());
Check(!moduleConsent.Contains(moduleDigest), "New module connection requires explicit approval");
moduleConsent.Remember(moduleDigest);
Check(moduleConsent.Contains(moduleDigest), "Don't ask again stores device-protected module consent");
Check(!new ModuleApprovals(moduleConsentDirectory, otherDevice).Contains(moduleDigest), "Moving module approval to another device requires review again");
moduleConsent.Clear(); Check(!moduleConsent.Contains(moduleDigest), "Reset module permissions revokes remembered approval");
await DownloadChecks.Run(TestDir("downloads"), device, Check);
RunGroups();

void RunGroups()
{
if (group is "all" or "records") SecurityRecordTests.Run(TestDir, device, Check, Reject);
if (group is "all" or "rotation") KeyRotationTests.Run(TestDir, device, Check, Reject);
var count = results.Count; File.WriteAllLines(Path.Combine(root, "results.txt"), results.Append($"\n{count} checks passed.")); Console.WriteLine($"\n{count} checks passed.");
}

sealed class TestDevice(byte[] key) : IDeviceProtector
{
    public byte[] Protect(byte[] bytes) => Codec.Encode(Crypto.Seal(key, bytes, "test-device"));
    public byte[] Unprotect(byte[] bytes) => Crypto.Open(key, Codec.Decode<SealedBox>(bytes), "test-device");
}
sealed class TestClock : TimeProvider
{
    private long timestamp;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => timestamp;
    public void Advance(TimeSpan duration) => timestamp += duration.Ticks;
}
