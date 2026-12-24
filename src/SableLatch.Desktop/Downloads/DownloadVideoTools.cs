using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace SableLatch.Desktop.Downloads;

internal sealed record DownloadVideoProgress(string Stage, double? Fraction);

internal sealed class DownloadVideoTools(string directory)
{
    internal const long DownloadBytes = 187_504_324;
    internal const string Versions = "yt-dlp 2026.12.12, FFmpeg 9.1, Deno 2.9.9";
    private const string Toolset = "yt-dlp-2026.12.12_ffmpeg-9.1_deno-2.9.9";
    private readonly SemaphoreSlim installation = new(1, 1);
    private string ToolDirectory => Path.Combine(Path.GetFullPath(directory), Toolset);

    // The host pins both upstream archives and extracted executables. EJS comes with yt-dlp.exe.
    private static readonly Asset[] Assets =
    [
        new("yt-dlp",
            "https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe",
            "4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6", 23_676_803, []),
        new("FFmpeg",
            "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip",
            "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd", 119_467_219,
            [new("ffmpeg-9.1-essentials_build/bin/ffmpeg.exe", "ffmpeg.exe", 110_590_976),
             new("ffmpeg-9.1-essentials_build/bin/ffprobe.exe", "ffprobe.exe", 110_374_912),
             new("ffmpeg-9.1-essentials_build/LICENSE", "ffmpeg-license.txt", 35_147)]),
        new("Deno",
            "https://github.com/denoland/deno/releases/download/v2.9.9/deno-x86_64-pc-windows-msvc.zip",
            "efdeb5d780faba02b4af2dddaaae6b360c188f97f0e43774df56e0240b7aeade", 44_360_302,
            [new("deno.exe", "deno.exe", 101_419_296)])
    ];

    private static readonly Tool[] Required =
    [
        new("yt-dlp.exe", 23_676_803, "4ECF269CF8D492DF9A1E5C8B52658A2B531BB18CB7739045229707FA3D8C76B6"),
        new("ffmpeg.exe", 110_590_976, "ED8F66CB877087A96F5BBB40A2944F0E764F2AD8870D5CB647360D912E62BC07"),
        new("ffprobe.exe", 110_374_912, "DF0199F606FAA88E9AD192732A7C3987ACFB647663534C297772E17730611A08"),
        new("deno.exe", 101_419_296, "0C4AF03C7512CD49FB3133539A75D4DF13359EA4DC60FBF0029C8303EC061B88")
    ];

    private sealed record Asset(string Name, string Url, string Sha256, long Size, ArchiveFile[] Entries);
    private sealed record ArchiveFile(string Entry, string Output, long Size);
    private sealed record Tool(string Name, long Size, string Sha256);

    internal string YtDlp => Path.Combine(ToolDirectory, "yt-dlp.exe");
    internal string FFmpeg => Path.Combine(ToolDirectory, "ffmpeg.exe");
    internal string FFprobe => Path.Combine(ToolDirectory, "ffprobe.exe");
    internal string Deno => Path.Combine(ToolDirectory, "deno.exe");
    internal bool IsInstalled => Required.All(tool => File.Exists(Path.Combine(ToolDirectory, tool.Name)));

    internal async Task InstallAsync(IProgress<DownloadVideoProgress>? progress, CancellationToken ct)
    {
        await installation.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsInstalled)
            {
                try { await ValidateAsync(ct).ConfigureAwait(false); return; }
                catch (InvalidDataException) { }
            }
            var root = Directory.CreateDirectory(Path.GetFullPath(directory)).FullName;
            RejectLinkedPath(root);
            RejectLinkedPath(ToolDirectory);
            var stage = Directory.CreateDirectory(Path.Combine(root, ".video-tools-" + Guid.NewGuid().ToString("N"))).FullName;
            var previous = Path.Combine(root, ".video-tools-old-" + Guid.NewGuid().ToString("N"));
            try
            {
                long transferred = 0;
                foreach (var asset in Assets)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromMinutes(10));
                    var path = Path.Combine(stage, asset.Entries.Length == 0 ? "yt-dlp.exe" : "asset.zip");
                    await DownloadAssetAsync(asset, path, transferred, progress, timeout.Token).ConfigureAwait(false);
                    if (asset.Entries.Length != 0)
                    {
                        progress?.Report(new($"Verifying {asset.Name}", null));
                        await ExtractAsync(asset, path, stage, timeout.Token).ConfigureAwait(false);
                        File.Delete(path);
                    }
                    transferred += asset.Size;
                }
                using (await OpenVerifiedAsync(stage, ct).ConfigureAwait(false)) { }
                ct.ThrowIfCancellationRequested();
                if (Directory.Exists(ToolDirectory)) Directory.Move(ToolDirectory, previous);
                try { Directory.Move(stage, ToolDirectory); }
                catch
                {
                    if (Directory.Exists(previous) && !Directory.Exists(ToolDirectory))
                        Directory.Move(previous, ToolDirectory);
                    throw;
                }
                TryRemoveOwnedDirectory(previous);
                progress?.Report(new("Video tools ready", 1));
            }
            finally { TryRemoveOwnedDirectory(stage); }
        }
        finally { installation.Release(); }
    }

    internal async Task ValidateAsync(CancellationToken ct)
    {
        using var lease = await OpenVerifiedAsync(ct).ConfigureAwait(false);
    }

    internal Task<IDisposable> OpenVerifiedAsync(CancellationToken ct) => OpenVerifiedAsync(ToolDirectory, ct);

    // Deny writes and replacement from the first hash read through process exit, including
    // descendant tools invoked by yt-dlp. Never infer executable integrity from timestamps.
    private sealed class ToolLease : IDisposable
    {
        internal readonly List<FileStream> Files = [];
        public void Dispose()
        {
            foreach (var file in Files) file.Dispose();
        }
    }

    private static async Task<IDisposable> OpenVerifiedAsync(string root, CancellationToken ct)
    {
        for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent) RejectLinkedPath(dir.FullName);
        var lease = new ToolLease();
        try
        {
            foreach (var tool in Required)
            {
                ct.ThrowIfCancellationRequested();
                var file = Path.Combine(root, tool.Name);
                RejectLinkedPath(file);
                if (!File.Exists(file)) throw new InvalidDataException("Video tools are missing. Reinstall them from Downloads settings.");
                var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true);
                lease.Files.Add(input);
                if (input.Length != tool.Size ||
                    Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false)) != tool.Sha256)
                    throw new InvalidDataException("A video tool failed integrity checks. Reinstall it from Downloads settings.");
            }
            if (Directory.EnumerateFileSystemEntries(root).Any(path =>
                !Required.Any(tool => tool.Name.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
                && !Path.GetFileName(path).Equals("ffmpeg-license.txt", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Unexpected files in the video tools folder. Reinstall the tools.");
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private static async Task DownloadAssetAsync(Asset asset, string path, long transferred,
        IProgress<DownloadVideoProgress>? progress, CancellationToken ct)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        var uri = new Uri(asset.Url);
        for (var redirects = 0; redirects < 5; redirects++)
        {
            if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                uri.IdnHost is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("A video tool download redirected outside GitHub.");
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Redirect or HttpStatusCode.RedirectMethod
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                uri = response.Headers.Location is { } target ? new Uri(uri, target) :
                    throw new InvalidDataException("GitHub returned an incomplete redirect.");
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length != asset.Size)
                throw new InvalidDataException("A video tool download has an unexpected size.");
            progress?.Report(new($"Downloading {asset.Name}", (double)transferred / DownloadBytes));
            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            long received = 0;
            long nextReport = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                var count = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (count == 0) break;
                received += count;
                if (received > asset.Size) throw new InvalidDataException("A video tool download exceeds its pinned size.");
                digest.AppendData(buffer.AsSpan(0, count));
                await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                if (clock.ElapsedMilliseconds >= nextReport)
                {
                    progress?.Report(new($"Downloading {asset.Name}", (double)(transferred + received) / DownloadBytes));
                    nextReport = clock.ElapsedMilliseconds + 250;
                }
            }
            if (received != asset.Size ||
                !Convert.ToHexString(digest.GetHashAndReset()).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A video tool did not match its pinned SHA-256.");
            return;
        }
        throw new InvalidDataException("Too many redirects while downloading a video tool.");
    }

    private static async Task ExtractAsync(Asset asset, string path, string stage, CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(path);
        foreach (var expected in asset.Entries)
        {
            var matches = archive.Entries.Where(entry => entry.FullName == expected.Entry).ToArray();
            if (matches.Length != 1 || matches[0].Length != expected.Size)
                throw new InvalidDataException("A video tool archive has unexpected contents.");
            await using var input = matches[0].Open();
            await using var output = new FileStream(Path.Combine(stage, expected.Output), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 128 * 1024, true);
            await input.CopyToAsync(output, ct).ConfigureAwait(false);
            if (output.Length != expected.Size) throw new InvalidDataException("A video tool could not be extracted.");
        }
    }

    internal static void RejectLinkedPath(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Sable Downloads needs an ordinary local folder or file.");
    }

    private static void TryRemoveOwnedDirectory(string path)
    {
        try
        {
            RejectLinkedPath(path);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
