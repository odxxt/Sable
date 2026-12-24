using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SableLatch.Desktop.Downloads;

internal enum DownloadVideoMode { Fast, Exact, Mp3, OriginalAudio }
internal sealed record DownloadVideoQuality(string Id, string Label);
internal sealed record DownloadVideoInfo(string Title, TimeSpan Duration, IReadOnlyList<DownloadVideoQuality> Qualities, bool HasAudio)
{
    public Uri? Thumbnail { get; init; }
}
internal sealed record DownloadVideoRequest(Uri Source, string QualityId, TimeSpan? From, TimeSpan? To, DownloadVideoMode Mode,
    string Workspace, string Destination);

internal sealed class DownloadVideoRestartRequiredException() :
    IOException("This video transfer cannot resume safely. Restart it from zero to make a new copy.");

internal sealed class DownloadVideoEngine(DownloadVideoTools tools)
{
    private const string AcceptedProtocol = "[protocol~='^(https|m3u8_native|http_dash_segments)$']";
    private const string KnownMedia = ".mp4|.m4a|.webm|.mkv|.mka|.opus|.ogg|.mp3|.aac|.flac|.wav|.mov|.ts";
    private sealed record VerifiedSource(Uri Uri, string Extractor);
    private sealed record LocalMedia(TimeSpan Duration, bool HasVideo, string? AudioCodec);
    private sealed record TransferReceipt(string Identity, string File, string Digest);

    internal async Task<DownloadVideoInfo> ProbeAsync(Uri source, CancellationToken ct, IProgress<string>? status = null)
    {
        status?.Report("Verifying video tools…");
        var verified = VerifySource(source);
        using var toolLease = await tools.OpenVerifiedAsync(ct).ConfigureAwait(false);
        var scratch = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sable-video-probe-" + Guid.NewGuid().ToString("N")));
        try
        {
            await using var proxy = new DownloadVideoProxy(status);
            return await ProbeAsync(verified, scratch.FullName, proxy, ct, status).ConfigureAwait(false);
        }
        finally
        {
            try { scratch.Delete(recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    internal async Task<string> RunAsync(DownloadVideoRequest request, IProgress<DownloadVideoProgress>? progress,
        CancellationToken ct, Func<CancellationToken, Task>? waitForUnlock = null)
    {
        var source = VerifySource(request.Source);
        if (!Enum.IsDefined(request.Mode)) throw new ArgumentException("Choose a supported video output.");
        var workspace = Directory.CreateDirectory(Path.GetFullPath(request.Workspace)).FullName;
        var destination = Directory.CreateDirectory(Path.GetFullPath(request.Destination)).FullName;
        DownloadVideoTools.RejectLinkedPath(workspace);
        DownloadVideoTools.RejectLinkedPath(destination);
        if (IsWithin(destination, workspace))
            throw new IOException("Choose a Downloads folder outside the temporary workspace.");

        var completedTransfer = Path.Combine(workspace, "transfer-ready.json");
        DownloadVideoTools.RejectLinkedPath(completedTransfer);
        if (!File.Exists(completedTransfer) && Directory.EnumerateFiles(workspace, "payload.*").Any())
            throw new DownloadVideoRestartRequiredException();

        using var toolLease = await tools.OpenVerifiedAsync(ct).ConfigureAwait(false);
        await using var proxy = new DownloadVideoProxy();
        progress?.Report(new("Reading video", null));
        var info = await ProbeAsync(source, workspace, proxy, ct).ConfigureAwait(false);
        var from = request.From ?? TimeSpan.Zero;
        var to = request.To ?? info.Duration;
        if (from < TimeSpan.Zero || to > info.Duration || to - from < TimeSpan.FromMilliseconds(100))
            throw new ArgumentException("Choose a clip of at least 0.1 seconds within the video.");
        var trimmed = from > TimeSpan.Zero || to < info.Duration;
        var duration = to - from;
        var format = SelectFormat(request, info);
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('|', source.Uri.AbsoluteUri, request.QualityId, request.Mode.ToString(),
                Seconds(from), Seconds(to), format, DownloadVideoTools.Versions))));
        var downloaded = await RecoverTransferAsync(workspace, completedTransfer, identity, ct).ConfigureAwait(false);
        if (downloaded == null)
        {
            if (Directory.EnumerateFiles(workspace, "payload.*").Any())
                throw new DownloadVideoRestartRequiredException();
            var args = YtArguments(source, proxy);
            args.AddRange(["--no-simulate", "--continue", "--part", "--no-overwrites", "--newline",
                "--no-mtime", "--abort-on-unavailable-fragments", "--max-filesize", "8G",
                "--format", format, "--merge-output-format", "mp4/mkv",
                "--progress", "--progress-delta", "0.25",
                "--progress-template", "download:SABLE_BYTES %(progress.downloaded_bytes)s %(progress.total_bytes)s %(progress.total_bytes_estimate)s",
                "--progress-template", "postprocess:SABLE_MERGE",
                "--print", "after_move:SABLE_FILE %(filepath)j",
                "--output", "payload.%(ext)s"]);
            if (trimmed && request.Mode == DownloadVideoMode.Fast)
            {
                args.AddRange(["--download-sections", $"*{Seconds(from)}-{Seconds(to)}",
                    "--downloader-args", "ffmpeg_i:-protocol_whitelist https,tls,tcp,httpproxy,crypto -tls_verify 1"]);
            }
            args.AddRange(["--", source.Uri.AbsoluteUri]);
            progress?.Report(new(trimmed && request.Mode == DownloadVideoMode.Fast ? "Downloading clip" : "Downloading", null));
            await DownloadVideoProcess.RunAsync(tools.YtDlp, args, workspace, TimeSpan.FromHours(2), line =>
            {
                if (line.StartsWith("SABLE_BYTES ", StringComparison.Ordinal)) ReportTransfer(line, progress);
                else if (line == "SABLE_MERGE") progress?.Report(new("Merging streams", null));
                else if (line.StartsWith("SABLE_FILE ", StringComparison.Ordinal))
                    downloaded = ReadMediaPath(workspace, line["SABLE_FILE ".Length..]);
            }, ct).ConfigureAwait(false);
            if (downloaded == null || !File.Exists(downloaded))
                throw new IOException("No playable file was saved. The source may no longer offer this quality.");
            var record = new TransferReceipt(identity, Path.GetFileName(downloaded), await HashAsync(downloaded, ct).ConfigureAwait(false));
            var receiptTemp = completedTransfer + ".tmp";
            DownloadVideoTools.RejectLinkedPath(receiptTemp);
            await File.WriteAllTextAsync(receiptTemp, JsonSerializer.Serialize(record), ct).ConfigureAwait(false);
            File.Move(receiptTemp, completedTransfer);
        }

        var media = await ReadMediaAsync(downloaded, workspace, ct).ConfigureAwait(false);
        if ((request.Mode is DownloadVideoMode.Fast or DownloadVideoMode.Exact) && !media.HasVideo ||
            (request.Mode is DownloadVideoMode.Mp3 or DownloadVideoMode.OriginalAudio) && media.AudioCodec == null)
            throw new IOException("The selected format did not contain the requested video or audio.");

        var final = downloaded;
        var convert = request.Mode == DownloadVideoMode.Exact && trimmed ||
            request.Mode == DownloadVideoMode.Mp3 && (trimmed || media.AudioCodec != "mp3" || media.HasVideo ||
                !Path.GetExtension(downloaded).Equals(".mp3", StringComparison.OrdinalIgnoreCase)) ||
            request.Mode == DownloadVideoMode.OriginalAudio && (trimmed || media.HasVideo);
        if (convert)
        {
            if (waitForUnlock != null)
            {
                progress?.Report(new("Waiting to process", null));
                await waitForUnlock(ct).ConfigureAwait(false);
            }
            final = await ConvertAsync(request.Mode, downloaded, workspace, from, trimmed ? duration : null, progress, ct)
                .ConfigureAwait(false);
            var output = await ReadMediaAsync(final, workspace, ct).ConfigureAwait(false);
            var targetDuration = trimmed ? duration : media.Duration;
            var tolerance = request.Mode == DownloadVideoMode.OriginalAudio ? 0.75 : 0.25;
            if (Math.Abs((output.Duration - targetDuration).TotalSeconds) > tolerance)
                throw new IOException("The processed file did not match the requested timing.");
            if (request.Mode == DownloadVideoMode.Exact ? !output.HasVideo :
                output.HasVideo || (request.Mode == DownloadVideoMode.Mp3 && output.AudioCodec != "mp3") || output.AudioCodec == null)
                throw new IOException("The processed file did not match the requested format.");
        }
        else if (trimmed && request.Mode == DownloadVideoMode.Fast &&
            (media.Duration < duration - TimeSpan.FromSeconds(2) || media.Duration > duration + TimeSpan.FromSeconds(15)))
        {
            throw new IOException("The source could not provide the selected clip in Fast cut. Try Exact cut.");
        }

        progress?.Report(new("Saving", null));
        var result = await PublishAsync(final, destination, info.Title, ct).ConfigureAwait(false);
        progress?.Report(new("Downloaded", 1));
        return result;
    }

    private async Task<DownloadVideoInfo> ProbeAsync(VerifiedSource source, string workspace, DownloadVideoProxy proxy,
        CancellationToken ct, IProgress<string>? status = null)
    {
        status?.Report("Connecting to the video site…");
        var args = YtArguments(source, proxy);
        args.AddRange(["--dump-single-json", "--skip-download", "--", source.Uri.AbsoluteUri]);
        string? metadata = null;
        try
        {
            await DownloadVideoProcess.RunAsync(tools.YtDlp, args, workspace, TimeSpan.FromSeconds(65),
                line => { if (line.StartsWith('{')) metadata = line; }, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            throw new IOException("Could not read this public video. Check the link, network and whether the source requires sign-in.");
        }
        if (metadata == null) throw new IOException("The source did not return supported video information.");
        status?.Report("Checking audio and video quality…");
        using var parsed = JsonDocument.Parse(metadata);
        var root = parsed.RootElement;
        if (root.TryGetProperty("entries", out _) || ReadString(root, "live_status") is "is_live" or "is_upcoming" or "post_live" ||
            ReadString(root, "availability") is "private" or "premium_only" or "subscriber_only" or "needs_auth" ||
            !root.TryGetProperty("duration", out var time) || time.ValueKind != JsonValueKind.Number ||
            !time.TryGetDouble(out double seconds) || seconds is <= 0 or > 43200 ||
            !root.TryGetProperty("formats", out var formats) || formats.ValueKind != JsonValueKind.Array)
            throw new IOException("Only public, finished videos with a known duration are supported.");
        var videoHeights = new HashSet<int>();
        var hasVideo = false;
        var hasAudio = false;
        foreach (var format in formats.EnumerateArray())
        {
            if (ReadString(format, "protocol") is not ("https" or "m3u8_native" or "http_dash_segments") ||
                format.TryGetProperty("has_drm", out var drm) && drm.ValueKind == JsonValueKind.True ||
                !Uri.TryCreate(ReadString(format, "url"), UriKind.Absolute, out var formatUri) ||
                formatUri.Scheme != "https" || !formatUri.IsDefaultPort || formatUri.UserInfo.Length != 0 ||
                !DownloadVideoProxy.IsMediaHost(formatUri.IdnHost)) continue;
            if (ReadString(format, "acodec") is { } a && a != "none") hasAudio = true;
            if (ReadString(format, "vcodec") is not { } v || v == "none") continue;
            hasVideo = true;
            if (format.TryGetProperty("height", out var rawHeight) && rawHeight.ValueKind == JsonValueKind.Number &&
                rawHeight.TryGetInt32(out var height) && height is > 0 and <= 8640) videoHeights.Add(height);
        }
        if (!hasVideo && !hasAudio) throw new IOException("This video has no downloadable public streams.");
        List<DownloadVideoQuality> quality = [];
        if (hasVideo) quality.Add(new("best", "Best available"));
        quality.AddRange(videoHeights.OrderDescending().Select(height => new DownloadVideoQuality(height.ToString(CultureInfo.InvariantCulture), $"{height}p")));
        Uri? image = null;
        if (source.Extractor == "youtube")
            image = new Uri("https://i.ytimg.com/vi/" + source.Uri.Query[3..] + "/mqdefault.jpg");
        else if (Uri.TryCreate(ReadString(root, "thumbnail"), UriKind.Absolute, out var candidate) &&
            candidate is { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 } &&
            candidate.IdnHost == "i.vimeocdn.com" && candidate.AbsoluteUri.Length < 2048)
            image = candidate;
        return new(CleanTitle(ReadString(root, "title")), TimeSpan.FromSeconds(seconds), quality, hasAudio) { Thumbnail = image };
    }

    private List<string> YtArguments(VerifiedSource source, DownloadVideoProxy proxy) =>
    [
        "--ignore-config", "--no-config-locations", "--no-plugin-dirs", "--no-remote-components", "--no-js-runtimes",
        "--js-runtimes", "deno:" + tools.Deno, "--ffmpeg-location", Path.GetDirectoryName(tools.FFmpeg)!,
        "--no-playlist", "--use-extractors", source.Extractor, "--no-cookies", "--no-cookies-from-browser",
        "--no-cache-dir", "--no-warnings", "--color", "never", "--no-progress", "--no-overwrites",
        "--proxy", proxy.Address, "--socket-timeout", "15", "--retries", "2", "--fragment-retries", "2",
        "--match-filters", "!is_live & !is_upcoming & !has_drm"
    ];

    private static string SelectFormat(DownloadVideoRequest request, DownloadVideoInfo info)
    {
        if (request.Mode is DownloadVideoMode.Mp3 or DownloadVideoMode.OriginalAudio)
        {
            if (!info.HasAudio) throw new IOException("This video has no supported audio stream.");
            return $"bestaudio{AcceptedProtocol}/best[acodec!=none]{AcceptedProtocol}";
        }
        if (!info.Qualities.Any(choice => choice.Id == request.QualityId))
            throw new IOException("That video quality is no longer available.");
        var height = request.QualityId == "best" ? "" : $"[height<={request.QualityId}]";
        var protocol = AcceptedProtocol;
        if (!info.HasAudio) return $"bestvideo*{height}{protocol}";
        return $"bestvideo[vcodec^=avc1]{height}{protocol}+bestaudio[ext=m4a]{protocol}/" +
            $"best[vcodec^=avc1]{height}{protocol}/bestvideo{height}{protocol}+bestaudio{protocol}/best{height}{protocol}";
    }

    private async Task<string> ConvertAsync(DownloadVideoMode mode, string input, string workspace, TimeSpan from, TimeSpan? duration,
        IProgress<DownloadVideoProgress>? progress, CancellationToken ct)
    {
        var extension = mode switch { DownloadVideoMode.Mp3 => ".mp3", DownloadVideoMode.Exact => ".mp4", _ => ".mka" };
        var output = Path.Combine(workspace, "processed" + extension);
        DownloadVideoTools.RejectLinkedPath(output);
        File.Delete(output);
        List<string> args = ["-nostdin", "-hide_banner", "-loglevel", "error", "-n", "-progress", "pipe:1",
            "-protocol_whitelist", "file,pipe"];
        if (from > TimeSpan.Zero) args.AddRange(["-ss", Seconds(from)]);
        args.AddRange(["-f", MediaDemuxer(input), "-i", input]);
        if (duration is { } length) args.AddRange(["-t", Seconds(length)]);
        args.AddRange(["-map_metadata", "-1", "-map_chapters", "-1"]);
        if (mode == DownloadVideoMode.Exact)
            args.AddRange(["-map", "0:v:0", "-map", "0:a:0?", "-c:v", "libx264", "-preset", "fast",
                "-threads", "4", "-pix_fmt", "yuv420p", "-c:a", "aac", "-movflags", "+faststart"]);
        else
        {
            args.AddRange(["-map", "0:a:0", "-vn"]);
            args.AddRange(mode == DownloadVideoMode.Mp3 ? ["-c:a", "libmp3lame", "-q:a", "2"] : ["-c:a", "copy"]);
        }
        args.Add(output);
        progress?.Report(new("Processing media", null));
        await DownloadVideoProcess.RunAsync(tools.FFmpeg, args, workspace, TimeSpan.FromHours(2), line =>
        {
            const string prefix = "out_time_us=";
            if (duration is { } total && line.StartsWith(prefix, StringComparison.Ordinal) &&
                long.TryParse(line.AsSpan(prefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds))
                progress?.Report(new("Processing media", Math.Clamp(microseconds / (total.TotalSeconds * 1_000_000), 0, 1)));
        }, ct).ConfigureAwait(false);
        return output;
    }

    private async Task<LocalMedia> ReadMediaAsync(string path, string workspace, CancellationToken ct)
    {
        DownloadVideoTools.RejectLinkedPath(path);
        if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new IOException("The video output is empty.");
        StringBuilder json = new();
        await DownloadVideoProcess.RunAsync(tools.FFprobe,
            ["-v", "error", "-protocol_whitelist", "file,pipe", "-f", MediaDemuxer(path), "-show_entries",
                "format=duration:stream=codec_type,codec_name", "-of", "json", path], workspace, TimeSpan.FromSeconds(30),
            line => { if (json.Length < 65_536) json.AppendLine(line); }, ct).ConfigureAwait(false);
        using var parsed = JsonDocument.Parse(json.ToString());
        var root = parsed.RootElement;
        if (!root.TryGetProperty("format", out var format) || !double.TryParse(ReadString(format, "duration"),
                NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || !double.IsFinite(seconds) ||
            seconds is <= 0 or > 43215 || !root.TryGetProperty("streams", out var streams))
            throw new IOException("The saved media file could not be verified.");
        var video = false;
        string? audio = null;
        foreach (var stream in streams.EnumerateArray())
        {
            var type = ReadString(stream, "codec_type");
            if (type == "video") video = true;
            else if (type == "audio") audio ??= ReadString(stream, "codec_name");
        }
        return new(TimeSpan.FromSeconds(seconds), video, audio);
    }

    private static async Task<string?> RecoverTransferAsync(string workspace, string receiptPath, string identity, CancellationToken ct)
    {
        DownloadVideoTools.RejectLinkedPath(receiptPath);
        if (!File.Exists(receiptPath)) return null;
        if (new FileInfo(receiptPath).Length > 2048) throw new DownloadVideoRestartRequiredException();
        TransferReceipt? receipt;
        try { receipt = JsonSerializer.Deserialize<TransferReceipt>(await File.ReadAllTextAsync(receiptPath, ct).ConfigureAwait(false)); }
        catch (JsonException) { throw new DownloadVideoRestartRequiredException(); }
        if (receipt == null || receipt.Identity != identity || string.IsNullOrWhiteSpace(receipt.File))
            throw new DownloadVideoRestartRequiredException();
        var path = ReadMediaPath(workspace, JsonSerializer.Serialize(receipt.File));
        if (!File.Exists(path) || await HashAsync(path, ct).ConfigureAwait(false) != receipt.Digest)
            throw new DownloadVideoRestartRequiredException();
        return path;
    }

    private static string ReadMediaPath(string workspace, string json)
    {
        var name = JsonSerializer.Deserialize<string>(json);
        if (string.IsNullOrEmpty(name)) throw new InvalidDataException("The video tool returned an empty output path.");
        var path = Path.IsPathFullyQualified(name) ? Path.GetFullPath(name) : Path.GetFullPath(name, workspace);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (!string.Equals(Path.GetDirectoryName(path), workspace, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileNameWithoutExtension(path) != "payload" || !KnownMedia.Split('|').Contains(extension))
            throw new InvalidDataException("The video tool returned an unexpected output path.");
        DownloadVideoTools.RejectLinkedPath(path);
        return path;
    }

    private static async Task<string> PublishAsync(string source, string destination, string title, CancellationToken ct)
    {
        var extension = Path.GetExtension(source);
        var temp = Path.Combine(destination, ".sable-video-" + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            var expected = await HashAsync(source, ct).ConfigureAwait(false);
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true))
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true))
            {
                await input.CopyToAsync(output, ct).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            if (await HashAsync(temp, ct).ConfigureAwait(false) != expected)
                throw new IOException("The saved video did not match the verified file.");
            if (OperatingSystem.IsWindows())
                await File.WriteAllTextAsync(temp + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n", ct).ConfigureAwait(false);
            for (var suffix = 0; suffix < 1000; suffix++)
            {
                var path = Path.Combine(destination, suffix == 0 ? title + extension : $"{title} ({suffix + 1}){extension}");
                ct.ThrowIfCancellationRequested();
                try { File.Move(temp, path); return path; }
                catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }
            }
            throw new IOException("There are too many files with this name in the destination.");
        }
        finally { File.Delete(temp); }
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        DownloadVideoTools.RejectLinkedPath(path);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
    }

    private static string MediaDemuxer(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".webm" or ".mkv" or ".mka" => "matroska",
        ".mp4" or ".m4a" or ".mov" => "mov",
        ".opus" or ".ogg" => "ogg",
        ".ts" => "mpegts",
        ".mp3" => "mp3",
        ".flac" => "flac",
        ".aac" => "aac",
        ".wav" => "wav",
        _ => throw new InvalidDataException("Unsupported local media container.")
    };

    private static void ReportTransfer(string line, IProgress<DownloadVideoProgress>? progress)
    {
        var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length == 4 && long.TryParse(fields[1], out var received) &&
            (long.TryParse(fields[2], out var total) || long.TryParse(fields[3], out total)) && total > 0)
            progress?.Report(new("Downloading", Math.Clamp((double)received / total, 0, 1)));
        else progress?.Report(new("Downloading", null));
    }

    internal static bool Supports(Uri uri)
    {
        try { VerifySource(uri); return true; }
        catch (ArgumentException) { return false; }
    }

    private static VerifiedSource VerifySource(Uri uri)
    {
        const string unsupported = "Video downloads support public YouTube and Vimeo video links.";
        if (!uri.IsAbsoluteUri || uri.Scheme != "https" || uri.UserInfo.Length != 0 || !uri.IsDefaultPort ||
            uri.AbsoluteUri.Length > 2048) throw new ArgumentException(unsupported);
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (uri.IdnHost is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be")
        {
            var id = uri.IdnHost == "youtu.be" && parts.Length == 1 ? parts[0] :
                parts.Length == 2 && parts[0] is ("shorts" or "embed") ? parts[1] :
                parts.SequenceEqual(["watch"]) ? uri.Query.TrimStart('?').Split('&')
                    .Where(part => part.StartsWith("v=", StringComparison.Ordinal)).Select(part => part[2..]).FirstOrDefault() : null;
            if (id != null && Regex.IsMatch(id, "^[A-Za-z0-9_-]{11}$", RegexOptions.CultureInvariant))
                return new(new Uri($"https://www.youtube.com/watch?v={id}"), "youtube");
        }
        if (uri.IdnHost is "vimeo.com" or "www.vimeo.com" or "player.vimeo.com")
        {
            var id = parts.Length == 1 && uri.IdnHost != "player.vimeo.com" ? parts[0] :
                parts.Length == 2 && uri.IdnHost == "player.vimeo.com" && parts[0] == "video" ? parts[1] : "";
            if (Regex.IsMatch(id, "^[0-9]{1,16}$", RegexOptions.CultureInvariant))
                return new(new Uri(uri.IdnHost == "player.vimeo.com"
                    ? $"https://player.vimeo.com/video/{id}" : $"https://vimeo.com/{id}"), "vimeo");
        }
        throw new ArgumentException(unsupported);
    }

    private static bool IsWithin(string path, string root) => path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static string CleanTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "Video";
        var invalid = Path.GetInvalidFileNameChars();
        var chars = title.Where(ch => !char.IsControl(ch) && CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.Format &&
            !invalid.Contains(ch)).Take(100).ToArray();
        var cleaned = new string(chars).Trim(' ', '.');
        return cleaned.Length == 0 ? "Video" :
            Regex.IsMatch(cleaned.Split('.')[0], "^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? "_" + cleaned : cleaned;
    }

    private static string? ReadString(JsonElement value, string name) =>
        value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
}
