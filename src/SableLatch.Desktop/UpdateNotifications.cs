using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace SableLatch.Desktop;

internal static class UpdateNotifications
{
    private const string Latest = "https://api.github.com/repos/odxxt/Sable/releases/latest";
    private static readonly object Gate = new();
    private static Task<byte[]>? inFlight;
    private static string Preference => Path.Combine(AppContext.BaseDirectory, "update-notifications.disabled");
    internal static bool Enabled => !File.Exists(Preference);
    internal static bool CheckDue(long last, long now) => last <= 0 || last > now || now - last >= TimeSpan.TicksPerDay;

    internal sealed record Release(string Tag, Version Build, string Hash);
    internal static Version Installed => Version.Parse(typeof(App).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()!.Version);

    internal static void SetEnabled(bool enabled)
    {
        if (enabled) File.Delete(Preference);
        else using (File.Open(Preference, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read)) { }
    }

    internal static async Task<Release?> CheckAsync(CancellationToken stop)
    {
        Task<byte[]> request;
        lock (Gate)
        {
            if (inFlight == null || inFlight.IsCompleted) inFlight = FetchAsync();
            request = inFlight;
        }
        var bytes = await request.WaitAsync(stop);
        var latest = ReadRelease(bytes);
        return latest.Build > Installed ? latest : null;
    }

    private static async Task<byte[]> FetchAsync()
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 512 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Sable-Update-Check");
        return await client.GetByteArrayAsync(Latest).ConfigureAwait(false);
    }

    internal static async Task<Release?> DailyAsync(CancellationToken stop)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sable");
        Directory.CreateDirectory(directory);
        var state = Path.Combine(directory, "last-update-check");
        var cache = Path.Combine(directory, "daily-release.json");
        var now = DateTime.UtcNow.Ticks;
        using (var file = File.Open(state, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            if (file.Length == sizeof(long))
            {
                using var reader = new BinaryReader(file, System.Text.Encoding.UTF8, leaveOpen: true);
                var last = reader.ReadInt64();
                if (!CheckDue(last, now))
                {
                    if (!File.Exists(cache) || new FileInfo(cache).Length > 512 * 1024) return null;
                    var cached = ReadRelease(File.ReadAllBytes(cache));
                    return cached.Build > Installed ? cached : null;
                }
            }
            File.Delete(cache);
            file.SetLength(0);
            using var writer = new BinaryWriter(file, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write(now);
        }
        stop.ThrowIfCancellationRequested();
        Task<byte[]> request;
        lock (Gate)
        {
            if (inFlight == null || inFlight.IsCompleted) inFlight = FetchAsync();
            request = inFlight;
        }
        var bytes = await request.WaitAsync(stop);
        var release = ReadRelease(bytes);
        var temporary = Path.Combine(directory, $"daily-release-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, cache, overwrite: true);
        }
        finally { File.Delete(temporary); }
        return release.Build > Installed ? release : null;
    }

    internal static Release ReadRelease(byte[] json)
    {
        using var document = JsonDocument.Parse(json);
        var release = document.RootElement;
        if (!release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False
            || !release.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.False
            || !release.TryGetProperty("tag_name", out var name) || name.GetString() is not { Length: > 1 } tag
            || tag[0] != 'v' || !Version.TryParse(tag.AsSpan(1), out var version)
            || version.Build is < 0 or > 65535 || version.Major > 65535 || version.Minor > 65535
            || version.Revision >= 0 || tag != "v" + version
            || !release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Invalid stable release.");
        Release? result = null;
        int signatures = 0;
        foreach (var asset in assets.EnumerateArray())
        {
            if (!asset.TryGetProperty("name", out var file)) continue;
            if (file.GetString() == $"Sable-{tag}-win-x64.zip.sig")
            {
                if (++signatures != 1 || !asset.TryGetProperty("size", out var length) ||
                    !length.TryGetInt64(out long signatureSize) || signatureSize != 64)
                    throw new InvalidDataException("Invalid release signature asset.");
                continue;
            }
            if (file.GetString() != $"Sable-{tag}-win-x64.zip") continue;
            if (result != null || !asset.TryGetProperty("digest", out var digest) || digest.GetString() is not { Length: 71 } hash
                || !hash.StartsWith("sha256:", StringComparison.Ordinal) || !hash[7..].All(Uri.IsHexDigit)
                || !asset.TryGetProperty("size", out var size) || !size.TryGetInt64(out var bytes) || bytes is <= 0 or > 268435456)
                throw new InvalidDataException("Invalid Windows package.");
            var build = 0;
            const string prefix = "Sable build ";
            if (asset.TryGetProperty("label", out var label) && label.GetString() is { Length: > 0 } text)
            {
                if (!text.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidDataException("Invalid build label.");
                var number = text[prefix.Length..];
                if (number.Length is < 1 or > 5 || !number.All(char.IsAsciiDigit) ||
                    !int.TryParse(number, out build) || build > 65535 || (number.Length > 1 && number[0] == '0'))
                    throw new InvalidDataException("Invalid build number.");
            }
            result = new Release(tag, new Version(version.Major, version.Minor, version.Build, build), hash[7..]);
        }
        // Discovery only. The installed helper authenticates the signature before opening the ZIP.
        if (result?.Build > Installed && signatures != 1) throw new InvalidDataException("Missing release signature.");
        return result ?? throw new InvalidDataException("Missing Windows package.");
    }
}
