using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;

namespace SableLatch.Desktop;

internal static class UpdateNotifications
{
    private const string Latest = "https://api.github.com/repos/odxxt/Sable/releases/latest";
    private static bool Enabled => File.Exists(Path.Combine(AppContext.BaseDirectory, "update-notifications.enabled"));

    internal sealed record Release(string Tag, Version Build, string Hash);
    internal static Version Installed => Version.Parse(typeof(App).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()!.Version);

    internal static async Task<Release?> CheckAsync(CancellationToken stop)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 512 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Sable-Update-Check");
        var latest = ReadRelease(await client.GetByteArrayAsync(Latest, stop));
        return latest.Build > Installed ? latest : null;
    }

    internal static async Task RunAsync(NotifyIcon tray, CancellationToken stop)
    {
        while (Enabled && !stop.IsCancellationRequested)
        {
            try
            {
                if (ReserveDailyCheck())
                {
                    var newer = await CheckAsync(stop);
                    if (newer != null && !stop.IsCancellationRequested && Enabled)
                        tray.ShowBalloonTip(8000, $"Sable {newer.Tag} is available",
                            "Open Settings > About Sable to check for updates.", ToolTipIcon.Info);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
                or OperationCanceledException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // A failed check must never interrupt vault access.
            }
            try { await Task.Delay(TimeSpan.FromHours(1), stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static bool ReserveDailyCheck()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sable");
        Directory.CreateDirectory(directory);
        using var file = File.Open(Path.Combine(directory, "last-update-check"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var now = DateTime.UtcNow.Ticks;
        if (file.Length == sizeof(long))
        {
            using var reader = new BinaryReader(file, System.Text.Encoding.UTF8, leaveOpen: true);
            var last = reader.ReadInt64();
            if (last > 0 && last <= now && now - last < TimeSpan.TicksPerDay) return false;
        }
        file.SetLength(0);
        using var writer = new BinaryWriter(file);
        writer.Write(now);
        return true;
    }

    internal static Release ReadRelease(byte[] json)
    {
        using var document = JsonDocument.Parse(json);
        var release = document.RootElement;
        if (!release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False
            || !release.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.False
            || !release.TryGetProperty("tag_name", out var name) || name.GetString() is not { Length: > 1 } tag
            || tag[0] != 'v' || !Version.TryParse(tag.AsSpan(1), out var version)
            || version.Build < 0 || version.Revision >= 0 || tag != "v" + version
            || !release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Invalid stable release.");
        Release? result = null;
        foreach (var asset in assets.EnumerateArray())
        {
            if (!asset.TryGetProperty("name", out var file) || file.GetString() != $"Sable-{tag}-win-x64.zip") continue;
            if (result != null || !asset.TryGetProperty("digest", out var digest) || digest.GetString() is not { Length: 71 } hash
                || !hash.StartsWith("sha256:", StringComparison.Ordinal) || !hash[7..].All(Uri.IsHexDigit)
                || !asset.TryGetProperty("size", out var size) || !size.TryGetInt64(out var bytes) || bytes is <= 0 or > 268435456)
                throw new InvalidDataException("Invalid Windows package.");
            var build = 0;
            const string prefix = "Sable build ";
            if (asset.TryGetProperty("label", out var label) && label.GetString() is string text
                && text.StartsWith(prefix, StringComparison.Ordinal))
            {
                var number = text[prefix.Length..];
                if (number.Length is < 1 or > 5 || !number.All(char.IsAsciiDigit) || !int.TryParse(number, out build))
                    throw new InvalidDataException("Invalid build number.");
            }
            result = new Release(tag, new Version(version.Major, version.Minor, version.Build, build), hash[7..]);
        }
        return result ?? throw new InvalidDataException("Missing Windows package.");
    }
}
