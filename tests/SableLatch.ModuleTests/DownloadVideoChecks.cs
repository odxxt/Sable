using System.IO;
using System.Net;
using SableLatch.Desktop.Downloads;

internal static class DownloadVideoChecks
{
    internal static async Task RunAsync(string root, Action<bool, string> check)
    {
        check(DownloadVideoEngine.Supports(new("https://www.youtube.com/watch?v=YE7VzlLtp-4&list=discarded")) &&
            DownloadVideoEngine.Supports(new("https://youtu.be/YE7VzlLtp-4")) &&
            DownloadVideoEngine.Supports(new("https://player.vimeo.com/video/1084537")),
            "Downloads accepts supported public single-video URL shapes");
        check(!DownloadVideoEngine.Supports(new("http://www.youtube.com/watch?v=YE7VzlLtp-4")) &&
            !DownloadVideoEngine.Supports(new("https://www.youtube.com:8443/watch?v=YE7VzlLtp-4")) &&
            !DownloadVideoEngine.Supports(new("https://www.youtube.com.evil.example/watch?v=YE7VzlLtp-4")) &&
            !DownloadVideoEngine.Supports(new("https://user@www.youtube.com/watch?v=YE7VzlLtp-4")) &&
            !DownloadVideoEngine.Supports(new("https://www.youtube.com/playlist?list=example")) &&
            !DownloadVideoEngine.Supports(new("https://vimeo.com/1084537/private-token")),
            "Video links reject insecure transport, lookalike origins, credentials and playlist or private links");
        check(DownloadVideoProxy.IsMediaHost("r1.googlevideo.com") &&
            !DownloadVideoProxy.IsMediaHost("googlevideo.com.example.test") &&
            !DownloadVideoProxy.IsMediaHost("localhost"),
            "Video tunnel restricts upstream hostnames");
        check(new[] { "0.0.0.0", "100.64.0.1", "127.0.0.1", "169.254.169.254", "192.168.0.1", "198.19.0.1",
                "224.0.0.1", "::1", "::ffff:127.0.0.1", "fd00::1", "2002:7f00:1::1", "2001:db8::1" }
            .Select(IPAddress.Parse).All(address => !DownloadVideoProxy.IsPublicAddress(address)),
            "Video tunnel rejects loopback, local, translated and reserved addresses");
        var invalidTools = new DownloadVideoTools(Path.Combine(root, "missing-video-tools"));
        var rejected = false;
        try { await invalidTools.ValidateAsync(CancellationToken.None); }
        catch (InvalidDataException) { rejected = true; }
        var fake = Path.Combine(Path.GetDirectoryName(invalidTools.YtDlp)!, "yt-dlp.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(fake)!);
        File.WriteAllBytes(fake, [1, 2, 3]);
        var blocked = false;
        try { using var lease = await invalidTools.OpenVerifiedAsync(CancellationToken.None); }
        catch (InvalidDataException) { blocked = true; }
        File.Delete(fake);
        check(blocked && !File.Exists(fake), "Damaged video tool fails verification and releases the read lock");
        check(!invalidTools.IsInstalled && rejected, "Downloads will not launch absent or incomplete video tools");
    }
}
