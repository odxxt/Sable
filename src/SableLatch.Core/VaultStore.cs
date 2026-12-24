using System.Security.Cryptography;

namespace SableLatch.Core;

public sealed class VaultEnvelope
{
    internal const string LegacyFormat = "SableLatch/1";
    internal const string CurrentFormat = "SableLatch/2";
    public string Format { get; set; } = LegacyFormat;
    public Guid VaultId { get; set; }
    public byte[] PasswordSalt { get; set; } = [];
    public byte[] DeviceGate { get; set; } = [];
    public SealedBox RecoveryGate { get; set; } = null!;
    public SealedBox Data { get; set; } = null!;
}

public sealed class VaultStore(string directory, IDeviceProtector device) : IAttachmentStore, IDisposable
{
    private readonly string directory = Path.GetFullPath(directory);
    private readonly IDeviceProtector device = device;
    private SessionKey? session;
    private byte[]? fileHash;
    private VaultEnvelope? envelope;
    public VaultDocument? Document { get; private set; }
    public string DirectoryPath => directory;
    public string FilePath => Path.Combine(directory, "vault.sable");
    public Guid VaultId => envelope?.VaultId ?? Guid.Empty;
    public bool Exists => File.Exists(FilePath);
    public bool IsUnlocked => session is not null && Document is not null;
    public bool UsesLegacyPasswordProfile => envelope?.Format == VaultEnvelope.LegacyFormat;
    public event EventHandler? Changed;
    public event EventHandler? Locked;
    private string Context(string purpose) => $"SableLatch/1/{VaultId:D}/{purpose}";

    public string Create(string password, string? recovery = null)
    {
        if (Exists || IsUnlocked) throw new InvalidOperationException("A vault already exists here.");
        Crypto.RequirePassword(password);
        recovery ??= Crypto.NewRecoveryKey();
        var recoveryKey = Crypto.ParseRecoveryKey(recovery);
        using var fresh = new KeyLease(Crypto.Random());
        envelope = new() { VaultId = Guid.NewGuid() };
        try
        {
            session = new(VaultId, fresh.Bytes, device);
            envelope.RecoveryGate = Crypto.Seal(recoveryKey, fresh.Bytes, Context("recovery"));
            SetPasswordGate(envelope, password, session);
            var doc = new VaultDocument();
            Commit(doc);
            return recovery;
        }
        catch { Lock(); throw; }
        finally { CryptographicOperations.ZeroMemory(recoveryKey); }
    }
    public void Unlock(string password)
    {
        Lock();
        var candidate = ReadEnvelope();
        byte[]? dk = OpenPasswordGate(candidate, password);
        try
        {
            Accept(candidate, dk);
        }
        finally { if (dk is not null) CryptographicOperations.ZeroMemory(dk); }
    }
    public void Recover(string recovery, string newPassword)
    {
        Crypto.RequirePassword(newPassword);
        Lock();
        var candidate = ReadEnvelope(); var rk = Crypto.ParseRecoveryKey(recovery); byte[]? dk = null;
        try
        {
            dk = Crypto.Open(rk, candidate.RecoveryGate, $"SableLatch/1/{candidate.VaultId:D}/recovery");
            Accept(candidate, dk);
            ChangePassword(newPassword);
        }
        catch { Lock(); throw; }
        finally { CryptographicOperations.ZeroMemory(rk); if (dk is not null) CryptographicOperations.ZeroMemory(dk); }
    }
    public QuickUnlockSession? CreateQuickUnlockSession()
    {
        RequireUnlocked();
        if (Document!.QuickUnlock is not { } config) return null;
        using var key = session!.Open();
        return new(VaultId, config, key.Bytes, envelope!.PasswordSalt, device);
    }
    public void UnlockWithPin(string pin, QuickUnlockSession ticket)
    {
        Lock(); var candidate = ReadEnvelope(); byte[]? key = null;
        try
        {
            key = ticket.Open(pin, candidate.VaultId, candidate.PasswordSalt);
            Accept(candidate, key);
            if (Document!.QuickUnlock?.Id != ticket.ConfigurationId)
                throw new CryptographicException("PIN configuration changed. Use your full password.");
        }
        catch { Lock(); throw; }
        finally { if (key is not null) CryptographicOperations.ZeroMemory(key); }
    }
    private VaultEnvelope ReadEnvelope()
    {
        if (!Exists || new FileInfo(FilePath).Length > 256L * 1024 * 1024) throw new InvalidDataException("Vault is missing or too large.");
        var bytes = File.ReadAllBytes(FilePath);
        var e = Codec.Decode<VaultEnvelope>(bytes);
        if (e.Format is not (VaultEnvelope.LegacyFormat or VaultEnvelope.CurrentFormat) ||
            e.VaultId == Guid.Empty || e.PasswordSalt is not { Length: 16 })
            throw new InvalidDataException("Unsupported vault format.");
        fileHash = SHA256.HashData(bytes);
        return e;
    }
    private void Accept(VaultEnvelope e, byte[] key)
    {
        var bytes = Crypto.Open(key, e.Data, $"SableLatch/1/{e.VaultId:D}/data");
        SessionKey? owner = null;
        try
        {
            var doc = Codec.Decode<VaultDocument>(bytes);
            var indexed = doc.Version == 2;
            if (indexed) doc.Version = 1;
            doc.Validate();
            ItemOperations.UpgradeTextEntries(doc);
            owner = new(e.VaultId, key, device);
            if (!indexed) doc.Items = doc.Items.Select(i => i.StorageCopy(owner, key)).ToList();
            foreach (var item in doc.Items) item.BindRecord(owner);
            envelope = e; session = owner; Document = doc; owner = null;
        }
        finally { owner?.Dispose(); CryptographicOperations.ZeroMemory(bytes); }
    }
    private void SetPasswordGate(VaultEnvelope target, string password, SessionKey owner)
    {
        target.Format = VaultEnvelope.CurrentFormat;
        target.PasswordSalt = Crypto.Random(16);
        var key = Crypto.Derive(password, target.PasswordSalt, PasswordKdf.Current);
        byte[]? gate = null;
        try { using var vaultKey = owner.Open(); gate = Codec.Encode(Crypto.Seal(key, vaultKey.Bytes, PasswordContext(target))); target.DeviceGate = device.Protect(gate); }
        finally { CryptographicOperations.ZeroMemory(key); if (gate is not null) CryptographicOperations.ZeroMemory(gate); }
    }
    private static string PasswordContext(VaultEnvelope target) => $"{target.Format}/{target.VaultId:D}/password";

    private byte[] OpenPasswordGate(VaultEnvelope target, string password)
    {
        var profile = target.Format == VaultEnvelope.CurrentFormat ? PasswordKdf.Current : PasswordKdf.Legacy;
        var bytes = device.Unprotect(target.DeviceGate);
        byte[]? key = null;
        try
        {
            key = Crypto.Derive(password, target.PasswordSalt, profile);
            return Crypto.Open(key, Codec.Decode<SealedBox>(bytes), PasswordContext(target));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            if (key is not null) CryptographicOperations.ZeroMemory(key);
        }
    }

    public void VerifyPassword(string password)
    {
        RequireUnlocked();
        var actual = OpenPasswordGate(envelope!, password);
        try
        {
            using var key = session!.Open();
            if (!CryptographicOperations.FixedTimeEquals(actual, key.Bytes)) throw new CryptographicException("Incorrect password.");
        }
        finally { CryptographicOperations.ZeroMemory(actual); }
    }
    public void ChangePassword(string password)
    {
        RequireUnlocked(); Crypto.RequirePassword(password);
        var candidate = Codec.Clone(envelope!);
        SetPasswordGate(candidate, password, session!);
        Commit(Document!.EditableCopy(), candidate);
    }
    // Replaces the vault data key as well as the recovery key. Rewrapping the old data key would
    // let an old vault copy and its recovery key open every later version of the vault.
    public string RotateRecoveryKey(string password, string? newPassword = null)
    {
        if (newPassword is not null)
        {
            Crypto.RequirePassword(newPassword);
            if (password == newPassword) throw new ArgumentException("Choose a different app password.");
        }
        VerifyPassword(password);
        var text = Crypto.NewRecoveryKey();
        using var fresh = new KeyLease(Crypto.Random());
        SessionKey? owner = new(VaultId, fresh.Bytes, device);
        var written = new Dictionary<Guid, Guid>();
        try
        {
            using var recoveryKey = new KeyLease(Crypto.ParseRecoveryKey(text));
            var next = Document!.EditableCopy();
            // New IDs leave the saved vault and its attachments usable until the commit below.
            foreach (var id in next.Items.SelectMany(i => i.Attachments).Distinct())
            {
                var plain = ReadAttachment(id);
                try { written.Add(id, WriteAttachment(plain, fresh.Bytes)); }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
            foreach (var item in next.Items) item.Attachments = item.Attachments.Select(id => written[id]).ToList();
            var candidate = Codec.Clone(envelope!);
            candidate.RecoveryGate = Crypto.Seal(recoveryKey.Bytes, fresh.Bytes, Context("recovery"));
            SetPasswordGate(candidate, newPassword ?? password, owner);
            Commit(next, candidate, owner);
            owner = null;
        }
        catch
        {
            foreach (var id in written.Values) TryDelete(AttachmentPath(id));
            throw;
        }
        finally { owner?.Dispose(); }
        foreach (var id in written.Keys) TryDelete(AttachmentPath(id));
        return text;
    }
    private static void TryDelete(string path)
    {
        // A leftover blob stays encrypted; CleanOrphanAttachments retries it.
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    public void Mutate(Action<VaultDocument> mutation)
    {
        RequireUnlocked(); var next = Document!.EditableCopy(); mutation(next); Commit(next);
        Changed?.Invoke(this, EventArgs.Empty);
    }
    private void Commit(VaultDocument next, VaultEnvelope? candidate = null, SessionKey? replacement = null)
    {
        next.Validate(); ItemOperations.UpgradeTextEntries(next);
        var owner = replacement ?? session!;
        using var key = owner.Open();
        var stored = next.CopyMetadata();
        stored.Revision++;
        stored.Version = 2;
        stored.Items = next.Items.Select(item => item.StorageCopy(owner, key.Bytes)).ToList();
        var bytes = Codec.Encode(stored);
        try
        {
            candidate ??= Codec.Clone(envelope!);
            candidate.Data = Crypto.Seal(key.Bytes, bytes, Context("data"));
            stored.Version = 1;
            foreach (var item in stored.Items) item.BindRecord(owner);
            var encrypted = Codec.Encode(candidate);
            if (encrypted.Length > 256 * 1024 * 1024) throw new InvalidDataException("This vault exceeds the current 256 MB metadata limit.");
            Directory.CreateDirectory(directory);
            if (fileHash is not null && (!Exists || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(File.ReadAllBytes(FilePath)), fileHash))) throw new IOException("The vault changed outside this app. Lock and reopen before saving.");
            if (fileHash is null && Exists) throw new IOException("Refusing to overwrite an existing vault.");
            var nextHash = SHA256.HashData(encrypted);
            AtomicWrite(FilePath, encrypted);
            if (Document?.QuickUnlock is { } previousPin) CryptographicOperations.ZeroMemory(previousPin.Verifier);
            fileHash = nextHash; envelope = candidate; Document = stored;
            if (replacement is not null) { session!.Dispose(); session = replacement; }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    internal static void AtomicWrite(string path, byte[] encrypted)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) { stream.Write(encrypted); stream.Flush(true); }
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public Guid SaveAttachment(ReadOnlySpan<byte> bytes)
    {
        RequireUnlocked();
        if (bytes.Length > 64 * 1024 * 1024) throw new ArgumentException("Attachments are limited to 64 MB in this version.");
        using var key = session!.Open();
        return WriteAttachment(bytes, key.Bytes);
    }
    private Guid WriteAttachment(ReadOnlySpan<byte> bytes, byte[] key)
    {
        var id = Guid.NewGuid(); Directory.CreateDirectory(Path.Combine(directory, "attachments"));
        AtomicWrite(AttachmentPath(id), Codec.Encode(Crypto.Seal(key, bytes, Context("attachment/" + id.ToString("D")))));
        return id;
    }
    public byte[] ReadAttachment(Guid id)
    {
        RequireUnlocked();
        var file = AttachmentPath(id);
        if (new FileInfo(file).Length > 100L * 1024 * 1024) throw new InvalidDataException("Attachment too large.");
        using var key = session!.Open();
        return Crypto.Open(key.Bytes, Codec.Decode<SealedBox>(File.ReadAllBytes(file)), Context("attachment/" + id.ToString("D")));
    }
    private string AttachmentPath(Guid id) => Path.Combine(directory, "attachments", id.ToString("N") + ".sableblob");
    public void CleanOrphanAttachments()
    {
        RequireUnlocked(); var used = Document!.Items.SelectMany(x => x.Attachments).ToHashSet();
        var folder = Path.Combine(directory, "attachments"); if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder, "*.sableblob"))
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id) && !used.Contains(id)) File.Delete(file);
    }
    internal RecoveryPackage RecoveryPackage()
    {
        RequireUnlocked();
        return new() { VaultId = VaultId, RecoveryGate = Codec.Clone(envelope!.RecoveryGate), Data = Codec.Clone(envelope.Data), Attachments = Document!.Items.SelectMany(x => x.Attachments).Distinct().ToDictionary(x => x, x => File.ReadAllBytes(AttachmentPath(x))) };
    }
    public static void RestorePackage(RecoveryPackage package, string recovery, string newPassword, string directory, IDeviceProtector device)
    {
        Crypto.RequirePassword(newPassword);
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("Restore into an empty folder to preserve any existing vault.");
        using var store = new VaultStore(directory, device);
        store.Restore(package, recovery, newPassword);
    }
    public void Restore(RecoveryPackage package, string recovery, string newPassword)
    {
        if (Exists || IsUnlocked) throw new IOException("A vault already exists here. Existing vaults are preserved.");
        Crypto.RequirePassword(newPassword);
        var rk = Crypto.ParseRecoveryKey(recovery); byte[]? dk = null;
        var store = this;
        try
        {
            dk = Crypto.Open(rk, package.RecoveryGate, $"SableLatch/1/{package.VaultId:D}/recovery");
            var candidate = new VaultEnvelope { VaultId = package.VaultId, RecoveryGate = package.RecoveryGate, Data = package.Data };
            store.Accept(candidate, dk);
            // Verify the whole restore before creating destination files. Normal unlock stays lazy.
            foreach (var item in store.Document!.Items) item.VerifyRecord();
            foreach (var id in store.Document!.Items.SelectMany(x => x.Attachments).Distinct())
            {
                if (File.Exists(store.AttachmentPath(id))) throw new IOException("An attachment already exists at the destination.");
                if (!package.Attachments.TryGetValue(id, out var blob)) throw new InvalidDataException("Backup is missing an attachment.");
                var plain = Crypto.Open(dk, Codec.Decode<SealedBox>(blob), store.Context("attachment/" + id.ToString("D")));
                CryptographicOperations.ZeroMemory(plain);
            }
            store.SetPasswordGate(candidate, newPassword, store.session!);
            Directory.CreateDirectory(directory);
            Directory.CreateDirectory(Path.Combine(directory, "attachments"));
            foreach (var id in store.Document.Items.SelectMany(x => x.Attachments).Distinct()) AtomicWrite(store.AttachmentPath(id), package.Attachments[id]);
            store.Commit(store.Document, candidate);
        }
        catch { Lock(); throw; }
        finally { CryptographicOperations.ZeroMemory(rk); if (dk is not null) CryptographicOperations.ZeroMemory(dk); }
    }
    private void RequireUnlocked() { if (!IsUnlocked) throw new InvalidOperationException("Unlock the vault first."); }
    public void Lock()
    {
        if (Document?.QuickUnlock is { } pin) CryptographicOperations.ZeroMemory(pin.Verifier);
        session?.Dispose();
        session = null; Document = null; envelope = null; fileHash = null;
        Locked?.Invoke(this, EventArgs.Empty);
    }
    public void Dispose() => Lock();
}
