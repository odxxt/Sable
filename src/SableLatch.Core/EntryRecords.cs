using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

// Resolve native imports from System32 only, never from the writable app folder.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace SableLatch.Core;

// Instances belong to one unlock session and are never serialized.
internal sealed class SessionKey : IDisposable
{
    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptProtectMemory([In, Out] byte[] data, uint size, uint flags);
    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectMemory([In, Out] byte[] data, uint size, uint flags);

    private byte[]? protectedBytes;
    private readonly IDeviceProtector device;
    internal Guid VaultId { get; }
    internal SessionKey(Guid vaultId, byte[] key, IDeviceProtector device)
    {
        VaultId = vaultId;
        this.device = device;
        protectedBytes = OperatingSystem.IsWindows() ? Transform(key, true) : device.Protect(key);
    }
    private static byte[] Transform(byte[] bytes, bool protect)
    {
        var copy = bytes.ToArray();
        var ok = protect ? CryptProtectMemory(copy, (uint)copy.Length, 0) : CryptUnprotectMemory(copy, (uint)copy.Length, 0);
        if (ok) return copy;
        CryptographicOperations.ZeroMemory(copy);
        throw new CryptographicException("Windows process memory protection failed.");
    }
    internal KeyLease Open()
    {
        lock (this)
        {
            var bytes = protectedBytes ?? throw new InvalidOperationException("Unlock the vault first.");
            return new(OperatingSystem.IsWindows() ? Transform(bytes, false) : device.Unprotect(bytes));
        }
    }
    public void Dispose()
    {
        lock (this)
        {
            if (protectedBytes is not null) CryptographicOperations.ZeroMemory(protectedBytes);
            protectedBytes = null;
        }
    }
}
internal sealed class KeyLease(byte[] bytes) : IDisposable
{
    internal byte[] Bytes { get; } = bytes;
    public void Dispose() => CryptographicOperations.ZeroMemory(Bytes);
}

internal sealed class EntryFields
{
    private static readonly JsonElement Empty = JsonSerializer.SerializeToElement(new { text = "" });
    public JsonElement Payload { get; set; } = Empty;
    public Dictionary<string, string> ScriptValues { get; set; } = [];
    public AdvancedEntry? Advanced { get; set; }
}

public sealed record EntryAppearance(string? Color, string? Kind, bool HasAction, bool CopiesOnRun, bool ConnectionCopies);
internal sealed record EntryRecord(SealedBox Box, EntryAppearance Appearance);

public sealed partial class VaultItem
{
    private EntryFields? fields = new();
    private EntryRecord? record;
    private SessionKey? session;
    private Guid recordId;
    private bool editable;

    [JsonIgnore] public EntryAppearance Appearance => record?.Appearance ?? BuildAppearance();
    private EntryAppearance BuildAppearance()
    {
        var advanced = fields!.Advanced;
        return new(advanced?.Color, advanced?.Action?.Kind, advanced?.Action?.Enabled == true,
            advanced?.Action?.CopyOnRun == true, Field("copyOnLaunch") == "true");
    }
    private static string Purpose(Guid vaultId, Guid itemId) => $"Sable/entry-fields/1/{vaultId:D}/{itemId:D}";
    private static KeyLease RecordKey(byte[] vaultKey, string purpose) =>
        new(HKDF.DeriveKey(HashAlgorithmName.SHA256, vaultKey, 32, info: Encoding.UTF8.GetBytes(purpose)));
    private EntryFields ReadFields()
    {
        if (fields is not null) return fields;
        using var key = session!.Open();
        var purpose = Purpose(session.VaultId, recordId);
        using var recordKey = RecordKey(key.Bytes, purpose);
        var bytes = Crypto.Open(recordKey.Bytes, record!.Box, purpose);
        try
        {
            var clear = Codec.Decode<EntryFields>(bytes);
            Validate(clear);
            if (editable) { fields = clear; record = null; session = null; }
            return clear;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    private EntryFields WritableFields()
    {
        if (fields is not null) return fields;
        if (!editable) throw new InvalidOperationException("Edit this entry through a vault transaction.");
        return ReadFields();
    }
    internal void ValidateFields()
    {
        if (fields is not null) Validate(fields);
    }
    private static void Validate(EntryFields fields)
    {
        if (fields.ScriptValues is null || fields.ScriptValues.Count > 20 ||
            fields.ScriptValues.Any(p => !ScriptBindings.IsValueName(p.Key) || p.Value is null || p.Value.Length > 100_000))
            throw new InvalidDataException("Invalid script fields.");
        fields.Advanced?.Validate();
    }
    internal void VerifyRecord() => _ = ReadFields();
    internal VaultItem PlainCopy()
    {
        if (fields is not null || editable) return Codec.Clone(this);
        var copy = (VaultItem)MemberwiseClone();
        copy.Attachments = [.. Attachments];
        copy.fields = ReadFields();
        copy.record = null;
        copy.session = null;
        copy.editable = false;
        return copy;
    }
    internal VaultItem EditableCopy()
    {
        if (fields is not null) return Codec.Clone(this);
        var copy = (VaultItem)MemberwiseClone();
        copy.Attachments = [.. Attachments];
        copy.editable = true;
        return copy;
    }
    internal VaultItem StorageCopy(SessionKey owner, byte[] key)
    {
        var sealedFields = record;
        if (sealedFields is null || session != owner || Id != recordId)
        {
            var display = Appearance;
            var bytes = Codec.Encode(ReadFields());
            try
            {
                var purpose = Purpose(owner.VaultId, Id);
                using var recordKey = RecordKey(key, purpose);
                sealedFields = new(Crypto.Seal(recordKey.Bytes, bytes, purpose), display);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        var copy = (VaultItem)MemberwiseClone();
        copy.Attachments = [.. Attachments];
        copy.editable = false;
        copy.record = null;
        copy.session = null;
        copy.fields = new() { Payload = JsonSerializer.SerializeToElement(sealedFields, Codec.Options) };
        return copy;
    }
    internal void BindRecord(SessionKey owner)
    {
        var entry = Payload.Deserialize<EntryRecord>(Codec.Options);
        if (entry?.Appearance is null || entry.Box?.Nonce is not { Length: 12 } ||
            entry.Box.Tag is not { Length: 16 } || entry.Box.Ciphertext is not { Length: > 0 })
            throw new InvalidDataException("Invalid encrypted entry.");
        fields = null;
        editable = false;
        recordId = Id;
        session = owner;
        record = entry;
    }
}
