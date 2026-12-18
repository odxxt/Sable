using System.Net.Http;
using System.Text.Json;
using System.Windows.Forms;

namespace SableLatch.Desktop;

internal static class UpdateNotifications
{
    private const string Latest = "https://api.github.com/repos/odxxt/Sable/releases/latest";
    private static bool Enabled => File.Exists(Path.Combine(AppContext.BaseDirectory, "update-notifications.enabled"));

    // Called once when the existing tray icon becomes available. Only the
    // explicit shell update command downloads a package or installs anything.
    internal static async Task RunAsync(NotifyIcon tray, CancellationToken stop)
    {
        if (!Enabled) return;
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 512 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Sable-Update-Check");
        var current = typeof(App).Assembly.GetName().Version!;
        while (Enabled && !stop.IsCancellationRequested)
        {
            try
            {
                if (ReserveDailyCheck())
                {
                    var json = await client.GetByteArrayAsync(Latest, stop);
                    var newer = NewerRelease(json, current);
                    if (newer != null && !stop.IsCancellationRequested && Enabled)
                        tray.ShowBalloonTip(8000, $"Sable {newer} is available",
                            @"Exit Sable, then run .\Sable.cmd update in its folder.", ToolTipIcon.Info);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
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

    internal static string? NewerRelease(byte[] json, Version current)
    {
        using var document = JsonDocument.Parse(json);
        var release = document.RootElement;
        if (!release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False
            || !release.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.False
            || !release.TryGetProperty("tag_name", out var name) || name.GetString() is not { Length: > 1 } tag
            || tag[0] != 'v' || !Version.TryParse(tag.AsSpan(1), out var version)
            || version.Build < 0 || version.Revision >= 0 || tag != "v" + version || version <= current
            || !release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.TryGetProperty("name", out var file) && file.GetString() == $"Sable-{tag}-win-x64.zip"
                && asset.TryGetProperty("digest", out var digest) && digest.GetString() is { Length: 71 } hash
                && hash.StartsWith("sha256:", StringComparison.Ordinal) && hash[7..].All(Uri.IsHexDigit))
                return tag;
        }
        return null;
    }
}
