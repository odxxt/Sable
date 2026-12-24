using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace SableLatch.Core.Downloads;

public sealed record DirectDownloadProbe(string SuggestedFileName, long? Length, bool SupportsResume)
{
    public Uri? PreviewImage { get; init; }
    public bool IsDownload { get; init; } = true;
}
public sealed record DirectDownloadRequest(Guid JobId, Uri Url, string OutputPath, bool Restart = false, string? Sha256 = null,
    bool RetainCompletion = false);
public sealed record DirectDownloadProgress(long BytesReceived, long? TotalBytes, double BytesPerSecond, int Connections);
public enum DirectDownloadStatus { Completed, RestartRequired }
public sealed record DirectDownloadOutcome(DirectDownloadStatus Status, string? OutputPath = null);

public sealed class DirectDownloadNetworkException(string message, TimeSpan? retryAfter = null) : HttpRequestException(message)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public sealed class DirectDownloadEngine : IDisposable
{
    private const int BufferSize = 128 * 1024;
    private const long LargeFile = 32L * 1024 * 1024;
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(30);
    private readonly IDeviceProtector protector;
    private readonly HttpClient http;
    private readonly bool ownsClient;

    private sealed class RestartDownloadException : Exception;
    private sealed record ByteRange(long Start, long End, string? Digest = null)
    {
        internal long Length => End - Start;
    }

    private sealed record PartialDownload(int Version, Guid JobId, string Destination, string Representation, long? Length,
        string? ETag, List<ByteRange> Completed, bool Complete = false, string? PublishedPath = null, string? Digest = null);

    private sealed record JobPaths(string Destination, string Part, string State)
    {
        internal string Folder => Path.GetDirectoryName(Destination)!;
    }

    private sealed record InitialResponse(HttpResponseMessage Response, Uri Address, long? Length, string? ETag) : IDisposable
    {
        public void Dispose() => Response.Dispose();
    }

    public DirectDownloadEngine(IDeviceProtector protector)
        : this(protector, DownloadNetwork.CreateClient(), true) { }

    // Allows deterministic response fixtures without sending traffic to a real server.
    public DirectDownloadEngine(IDeviceProtector protector, HttpClient client)
        : this(protector, client, false) { }

    private DirectDownloadEngine(IDeviceProtector protector, HttpClient client, bool ownsClient)
    {
        this.protector = protector;
        http = client;
        this.ownsClient = ownsClient;
    }

    public void Dispose()
    {
        if (ownsClient) http.Dispose();
    }

    public async Task<DirectDownloadProbe> ProbeAsync(Uri uri, CancellationToken token, IProgress<string>? status = null)
    {
        status?.Report("Contacting the file server…");
        using var initial = await OpenInitialAsync(uri, token, status).ConfigureAwait(false);
        status?.Report("Reading the file name and size…");
        var headers = initial.Response.Content.Headers;
        var name = headers.ContentDisposition?.FileNameStar ?? headers.ContentDisposition?.FileName ??
            Uri.UnescapeDataString(initial.Address.Segments.LastOrDefault() ?? "download");
        return new(DownloadFileName.Sanitize(name.Trim('"')), initial.Length, initial.ETag != null)
        {
            IsDownload = IsFileResponse(headers, name),
            PreviewImage = initial.Address.Scheme == "https" && initial.Length is > 0 and <= 524288 &&
                headers.ContentType?.MediaType is "image/png" or "image/jpeg" ? initial.Address : null
        };
    }

    private static bool IsFileResponse(HttpContentHeaders headers, string name)
    {
        // A successful HTTP status can also mean a landing page or a sign-in form.
        if (string.Equals(headers.ContentDisposition?.DispositionType, "attachment", StringComparison.OrdinalIgnoreCase)) return true;
        var type = headers.ContentType?.MediaType?.ToLowerInvariant();
        if (type is "text/html" or "application/xhtml+xml") return false;
        if (type != null && (type.StartsWith("audio/") || type.StartsWith("video/") || type.StartsWith("image/") ||
            type is "application/pdf" or "application/zip" or "application/octet-stream" or "application/gzip")) return true;
        return Path.GetExtension(name.Trim('"')).ToLowerInvariant() is not
            ("" or ".htm" or ".html" or ".php" or ".asp" or ".aspx" or ".jsp" or ".xhtml");
    }

    public void Discard(DirectDownloadRequest request)
    {
        var paths = GetPaths(request);
        AssertOrdinaryPath(paths.Folder);
        Discard(paths);
    }

    public async Task<DirectDownloadOutcome> RunAsync(DirectDownloadRequest request,
        IProgress<DirectDownloadProgress>? progress, CancellationToken token)
    {
        var source = DownloadNetwork.Validate(request.Url);
        var paths = GetPaths(request);
        if (request.Sha256 != null && (request.Sha256.Length != 64 || !request.Sha256.All(Uri.IsHexDigit)))
            throw new ArgumentException("Enter a valid SHA-256 checksum.");
        Directory.CreateDirectory(paths.Folder);
        AssertOrdinaryPath(paths.Folder);
        AssertOrdinaryPath(paths.Part);
        AssertOrdinaryPath(paths.State);
        if (request.Restart) Discard(paths);
        try
        {
            var state = ReadState(paths, request.JobId);
            if (state == null)
            {
                if (File.Exists(paths.Part)) throw new RestartDownloadException();
                using var initial = await OpenInitialAsync(source, token).ConfigureAwait(false);
                AssertFreeSpace(paths.Folder, initial.Length ?? 0);
                state = new PartialDownload(1, request.JobId, paths.Destination, initial.Address.AbsoluteUri, initial.Length, initial.ETag, []);
                using var part = OpenPart(paths, FileMode.CreateNew);
                WriteState(paths, state);
                if (state.ETag == null)
                    state = await SaveFullResponseAsync(initial.Response, part, paths, state, progress, token).ConfigureAwait(false);
                else
                {
                    initial.Dispose();
                    state = await SaveRangesAsync(source, part, paths, state, progress, token).ConfigureAwait(false);
                }
            }
            else if (!state.Complete)
            {
                if (state.ETag == null || !File.Exists(paths.Part)) throw new RestartDownloadException();
                using var part = OpenPart(paths, FileMode.Open);
                if (part.Length > state.Length || state.Completed.Any(range => range.End > part.Length))
                    throw new RestartDownloadException();
                await VerifyRecordedRangesAsync(part.SafeFileHandle, state.Completed, token).ConfigureAwait(false);
                AssertFreeSpace(paths.Folder, state.Length!.Value - state.Completed.Sum(x => x.Length));
                state = await SaveRangesAsync(source, part, paths, state, progress, token).ConfigureAwait(false);
            }
            else if (File.Exists(paths.Part) && state.Completed.Count != 0)
            {
                using var part = OpenPart(paths, FileMode.Open);
                await VerifyRecordedRangesAsync(part.SafeFileHandle, state.Completed, token).ConfigureAwait(false);
            }
            return await PublishAsync(paths, state, request.Sha256, request.RetainCompletion, token).ConfigureAwait(false);
        }
        catch (RestartDownloadException) { return new(DirectDownloadStatus.RestartRequired); }
    }

    private static FileStream OpenPart(JobPaths paths, FileMode mode) =>
        new(paths.Part, mode, FileAccess.ReadWrite, FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.RandomAccess);

    private async Task<InitialResponse> OpenInitialAsync(Uri source, CancellationToken token, IProgress<string>? status = null)
    {
        var first = await SendAsync(source, new ByteRange(0, 1), null, token, status).ConfigureAwait(false);
        status?.Report("Checking resume support…");
        try
        {
            CheckStatus(first.Response, allowProbeFallback: true);
            if (first.Response.StatusCode == HttpStatusCode.OK)
                return FullResponse(first.Response, first.Address);
            if (first.Response.StatusCode == HttpStatusCode.PartialContent && IdentityEncoded(first.Response) &&
                first.Response.Content.Headers.ContentRange is { From: 0, To: 0, Length: > 0 } range &&
                range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) &&
                first.Response.Content.Headers.ContentLength is null or 1 &&
                StrongETag(first.Response) is { } etag)
            {
                using var body = await first.Response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                var sample = new byte[2];
                if (await ReadAsync(body, sample, timeout, token).ConfigureAwait(false) != 1 ||
                    await ReadAsync(body, sample, timeout, token).ConfigureAwait(false) != 0)
                    throw new InvalidDataException("The server returned an invalid range probe.");
                return new(first.Response, first.Address, range.Length, etag);
            }
        }
        catch { first.Response.Dispose(); throw; }
        first.Response.Dispose();

        // Some servers honor Range but omit a strong validator. A complete GET still works.
        status?.Report("Checking the full file response…");
        var full = await SendAsync(source, null, null, token, status).ConfigureAwait(false);
        try
        {
            CheckStatus(full.Response);
            return FullResponse(full.Response, full.Address);
        }
        catch { full.Response.Dispose(); throw; }
    }

    private static InitialResponse FullResponse(HttpResponseMessage response, Uri address)
    {
        if (response.StatusCode != HttpStatusCode.OK || !IdentityEncoded(response) || response.Content.Headers.ContentRange != null)
            throw new InvalidDataException("The server did not provide an ordinary file download.");
        return new(response, address, response.Content.Headers.ContentLength, null);
    }

    private async Task<(HttpResponseMessage Response, Uri Address)> SendAsync(Uri address, ByteRange? range, string? etag, CancellationToken token, IProgress<string>? status = null)
    {
        address = DownloadNetwork.Validate(address);
        for (var redirects = 0; redirects <= 5; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address)
            {
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact
            };
            request.Headers.UserAgent.ParseAdd("Sable-Downloads");
            request.Headers.AcceptEncoding.ParseAdd("identity");
            if (range != null) request.Headers.Range = new RangeHeaderValue(range.Start, range.End - 1);
            if (etag != null) request.Headers.IfRange = new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(etag));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(NetworkTimeout);
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new DirectDownloadNetworkException("The download server timed out."); }
            catch (HttpRequestException) { throw new DirectDownloadNetworkException("Could not connect to the download server."); }
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return (response, address);
            using (response)
            {
                if (response.Headers.Location is not { } location || !Uri.TryCreate(address, location, out var target))
                    throw new InvalidDataException("The download server supplied an invalid redirect.");
                if (address.Scheme == "https" && target.Scheme != "https")
                    throw new InvalidDataException("The server tried to redirect this secure download to an insecure address.");
                status?.Report("Following a server redirect…");
                address = DownloadNetwork.Validate(target);
            }
        }
        throw new InvalidDataException("The download server supplied too many redirects.");
    }

    private static void CheckStatus(HttpResponseMessage response, bool allowProbeFallback = false)
    {
        var status = (int)response.StatusCode;
        if (status is 408 or 425 or 429 or 500 or 502 or 503 or 504)
        {
            var after = response.Headers.RetryAfter?.Delta;
            if (after == null && response.Headers.RetryAfter?.Date is { } date) after = date - DateTimeOffset.UtcNow;
            throw new DirectDownloadNetworkException($"The server is temporarily unavailable ({status}).", after);
        }
        if (status >= 400 && !(allowProbeFallback && status == 416))
            throw new IOException($"The server refused the download ({status}).");
    }

    private static string? StrongETag(HttpResponseMessage response) =>
        response.Headers.ETag is { IsWeak: false, Tag: not "*" } tag ? tag.Tag : null;

    private static bool IdentityEncoded(HttpResponseMessage response) =>
        response.Content.Headers.ContentEncoding.All(value => value.Equals("identity", StringComparison.OrdinalIgnoreCase));

    private static async Task<int> ReadAsync(Stream stream, byte[] buffer, CancellationTokenSource timeout, CancellationToken token)
    {
        timeout.CancelAfter(NetworkTimeout);
        try { return await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new DirectDownloadNetworkException("The download stalled."); }
        catch (IOException) { throw new DirectDownloadNetworkException("The connection was interrupted."); }
        finally { if (!timeout.IsCancellationRequested) timeout.CancelAfter(Timeout.InfiniteTimeSpan); }
    }

    private async Task<PartialDownload> SaveFullResponseAsync(HttpResponseMessage response, FileStream part, JobPaths paths,
        PartialDownload state, IProgress<DirectDownloadProgress>? progress, CancellationToken token)
    {
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        var buffer = new byte[BufferSize];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var meter = new TransferMeter(progress, state.Length);
        meter.Start(0, 1);
        long received = 0;
        while (true)
        {
            var count = await ReadAsync(stream, buffer, timeout, token).ConfigureAwait(false);
            if (count == 0) break;
            if (state.Length is { } length && length - received < count)
                throw new InvalidDataException("The download exceeded the size reported by the server.");
            await part.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            hash.AppendData(buffer, 0, count);
            received = checked(received + count);
            meter.Add(count);
        }
        if (state.Length is { } expected && expected != received)
            throw new DirectDownloadNetworkException("The download ended before the complete file arrived.");
        part.Flush(flushToDisk: true);
        state = state with { Complete = true, Length = received, Digest = Convert.ToHexString(hash.GetHashAndReset()) };
        WriteState(paths, state);
        meter.Start(received, 0);
        return state;
    }

    private async Task<PartialDownload> SaveRangesAsync(Uri source, FileStream part, JobPaths paths, PartialDownload state,
        IProgress<DirectDownloadProgress>? progress, CancellationToken token)
    {
        var total = state.Length!.Value;
        var meter = new TransferMeter(progress, total);
        var limit = total >= LargeFile ? DownloadNetwork.MaxStreams : 1;
        var chunkSize = total < LargeFile ? Math.Min(1024L * 1024, Math.Max(64 * 1024, total / 4)) :
            Math.Max(2L * 1024 * 1024, (total - 1) / 4096 + 1);
        var tuning = new ConnectionTuning(limit);
        var failures = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var confirmed = state.Completed.Sum(x => x.Length);
            if (confirmed == total) break;
            // A stable snapshot of missing ranges lets faster lanes keep working
            // while slower responses finish. Only fully verified ranges are committed.
            var todo = new Queue<ByteRange>(MissingRanges(state.Completed, total, chunkSize));
            if (todo.Count == 0) throw new RestartDownloadException();
            var active = new List<Task<(ByteRange Range, Exception? Error)>>();
            var completed = new List<ByteRange>();
            var errors = new List<Exception>();
            var elapsed = Stopwatch.StartNew();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            meter.Start(confirmed, Math.Min(tuning.Connections, todo.Count));
            try
            {
                while (active.Count > 0 || (todo.Count > 0 && errors.Count == 0 && !token.IsCancellationRequested))
                {
                    while (errors.Count == 0 && !token.IsCancellationRequested && active.Count < tuning.Connections &&
                        todo.TryDequeue(out var range))
                        active.Add(TrySaveRangeAsync(source, part.SafeFileHandle, state, range, meter, stop.Token));
                    if (active.Count == 0) break;
                    meter.SetActive(active.Count);
                    var finished = await Task.WhenAny(active).ConfigureAwait(false);
                    active.Remove(finished);
                    var result = await finished.ConfigureAwait(false);
                    if (result.Error != null) errors.Add(result.Error);
                    else completed.Add(result.Range);
                    if (completed.Count >= tuning.Connections) Checkpoint();
                }
                Checkpoint();
            }
            finally
            {
                stop.Cancel();
                await Task.WhenAll(active).ConfigureAwait(false);
            }
            void Checkpoint()
            {
                if (completed.Count == 0) return;
                part.Flush(flushToDisk: true);
                state = state with { Completed = state.Completed.Concat(completed).OrderBy(range => range.Start).ToList() };
                WriteState(paths, state);
                if (total >= LargeFile && errors.Count == 0 && completed.Count >= tuning.Connections)
                    tuning.Observe(completed.Sum(x => x.Length), elapsed.Elapsed.TotalSeconds);
                elapsed.Restart();
                completed.Clear();
            }
            token.ThrowIfCancellationRequested();
            if (errors.Any(e => e is RestartDownloadException)) throw new RestartDownloadException();
            var error = errors.FirstOrDefault();
            if (error != null)
            {
                if (errors.FirstOrDefault(value => value != null && value is not DirectDownloadNetworkException) is { } fatal)
                    throw fatal;
                tuning.Reduce();
                var delayed = errors.OfType<DirectDownloadNetworkException>()
                    .MaxBy(failure => failure.RetryAfter);
                var wait = delayed?.RetryAfter ?? TimeSpan.Zero;
                meter.Start(state.Completed.Sum(x => x.Length), 0);
                if (++failures >= 6 || wait > TimeSpan.FromSeconds(60)) throw delayed ?? error;
                var delay = TimeSpan.FromMilliseconds(500 * Math.Pow(2, failures - 1) + Random.Shared.Next(250));
                await Task.Delay(wait > delay ? wait : delay, token).ConfigureAwait(false);
            }
        }
        if (part.Length != total) throw new RestartDownloadException();
        state = state with { Complete = true };
        WriteState(paths, state);
        meter.Start(total, 0);
        return state;
    }

    private async Task<(ByteRange Range, Exception? Error)> TrySaveRangeAsync(Uri source, SafeFileHandle file,
        PartialDownload state, ByteRange range, TransferMeter meter, CancellationToken token)
    {
        try
        {
            var download = await SendAsync(source, range, state.ETag, token).ConfigureAwait(false);
            using var response = download.Response;
            if (response.StatusCode is HttpStatusCode.RequestedRangeNotSatisfiable or HttpStatusCode.PreconditionFailed)
                throw new RestartDownloadException();
            CheckStatus(response);
            if (response.StatusCode != HttpStatusCode.PartialContent ||
                !StringComparer.Ordinal.Equals(state.Representation, download.Address.AbsoluteUri) ||
                !StringComparer.Ordinal.Equals(state.ETag, StrongETag(response)) || !IdentityEncoded(response) ||
                response.Content.Headers.ContentRange is not { } info || !info.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
                info.From != range.Start || info.To != range.End - 1 || info.Length != state.Length ||
                (response.Content.Headers.ContentLength is { } length && length != range.Length))
                throw new RestartDownloadException();
            using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[BufferSize];
            var offset = range.Start;
            while (true)
            {
                var count = await ReadAsync(stream, buffer, timeout, token).ConfigureAwait(false);
                if (count == 0) break;
                if (range.End - offset < count) throw new RestartDownloadException();
                await RandomAccess.WriteAsync(file, buffer.AsMemory(0, count), offset, token).ConfigureAwait(false);
                hash.AppendData(buffer, 0, count);
                offset += count;
                meter.Add(count);
            }
            if (offset != range.End) throw new DirectDownloadNetworkException("The connection ended before the requested range arrived.");
            return (range with { Digest = Convert.ToHexString(hash.GetHashAndReset()) }, null);
        }
        catch (Exception ex) when (ex is RestartDownloadException or DirectDownloadNetworkException or IOException or
            InvalidDataException or UnauthorizedAccessException or ArgumentException or OperationCanceledException)
        {
            return (range, ex);
        }
    }

    private static IEnumerable<ByteRange> MissingRanges(List<ByteRange> completed, long total, long chunkSize)
    {
        long offset = 0;
        foreach (var known in completed.Append(new ByteRange(total, total)))
        {
            while (offset < known.Start)
            {
                var end = offset + Math.Min(chunkSize, known.Start - offset);
                yield return new(offset, end);
                offset = end;
            }
            offset = known.End;
        }
    }

    private static bool ValidRecordedRanges(List<ByteRange> ranges, long? length)
    {
        long previousEnd = 0;
        foreach (var range in ranges)
        {
            if (range.Start < previousEnd || range.End <= range.Start || range.End > length ||
                range.Digest is not { Length: 64 } || !range.Digest.All(Uri.IsHexDigit))
                return false;
            previousEnd = range.End;
        }
        return ranges.Count == 0 || length > 0;
    }

    private static async Task VerifyRecordedRangesAsync(SafeFileHandle file, List<ByteRange> ranges, CancellationToken token)
    {
        var bytes = new byte[BufferSize];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var range in ranges)
        {
            var offset = range.Start;
            while (offset < range.End)
            {
                var count = (int)Math.Min(bytes.Length, range.End - offset);
                var read = await RandomAccess.ReadAsync(file, bytes.AsMemory(0, count), offset, token).ConfigureAwait(false);
                if (read == 0) throw new RestartDownloadException();
                hash.AppendData(bytes, 0, read);
                offset += read;
            }
            if (!StringComparer.Ordinal.Equals(range.Digest, Convert.ToHexString(hash.GetHashAndReset())))
                throw new RestartDownloadException();
        }
    }

    private sealed class ConnectionTuning(int connections)
    {
        internal int Connections { get; private set; } = connections;
        private int windows;
        private long bytes;
        private double seconds, baseline;
        private int cooldown;

        internal void Observe(long downloaded, double elapsed)
        {
            bytes += downloaded;
            seconds += elapsed;
            if (++windows < 2 || seconds < 2) return;
            var rate = bytes / seconds;
            windows = 0;
            bytes = 0;
            seconds = 0;
            if (baseline > 0 && rate < baseline * 1.1)
            {
                Connections = Math.Max(1, Connections - 1);
                cooldown = 4;
                baseline = 0;
                return;
            }
            if (cooldown > 0) { cooldown--; return; }
            if (Connections >= DownloadNetwork.MaxStreams) { baseline = 0; return; }
            baseline = rate;
            Connections++;
        }

        internal void Reduce()
        {
            Connections = Math.Max(1, Connections / 2);
            cooldown = 4;
            baseline = 0;
            windows = 0;
            bytes = 0;
            seconds = 0;
        }
    }

    private sealed class TransferMeter(IProgress<DirectDownloadProgress>? progress, long? total)
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long received, lastBytes, lastTime;
        private int connections;

        internal void Start(long amount, int active)
        {
            lock (clock)
            {
                received = lastBytes = amount;
                connections = active;
                Report(0);
            }
        }

        internal void SetActive(int active)
        {
            lock (clock) connections = active;
        }

        internal void Add(int amount)
        {
            if (progress == null) return;
            lock (clock)
            {
                received += amount;
                var elapsed = clock.ElapsedMilliseconds - lastTime;
                if (elapsed >= 250) Report(1000d * (received - lastBytes) / elapsed);
            }
        }

        private void Report(double speed)
        {
            progress?.Report(new(received, total, speed, connections));
            lastBytes = received;
            lastTime = clock.ElapsedMilliseconds;
        }
    }

    private PartialDownload? ReadState(JobPaths paths, Guid id)
    {
        if (!File.Exists(paths.State)) return null;
        if (new FileInfo(paths.State).Length > 1024 * 1024) throw new RestartDownloadException();
        try
        {
            var plain = protector.Unprotect(File.ReadAllBytes(paths.State));
            try
            {
                var state = JsonSerializer.Deserialize<PartialDownload>(plain);
                if (state is { Version: 1, Length: not < 0, Completed: { Count: <= 8192 } } &&
                    state.JobId == id && StringComparer.OrdinalIgnoreCase.Equals(state.Destination, paths.Destination) &&
                    Uri.TryCreate(state.Representation, UriKind.Absolute, out _) &&
                    ValidRecordedRanges(state.Completed, state.Length) &&
                    (state.ETag == null || (state.Length > 0 && EntityTagHeaderValue.TryParse(state.ETag, out var tag) && !tag.IsWeak && tag.Tag != "*")) &&
                    (state.PublishedPath == null || (state.Complete && state.Digest is { Length: 64 } && state.Digest.All(Uri.IsHexDigit) &&
                        StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(state.PublishedPath), paths.Folder))))
                    return state;
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception ex) when (ex is IOException or JsonException or CryptographicException or ArgumentException or System.ComponentModel.Win32Exception) { }
        throw new RestartDownloadException();
    }

    private void WriteState(JobPaths paths, PartialDownload state)
    {
        AssertOrdinaryPath(paths.State);
        var plain = JsonSerializer.SerializeToUtf8Bytes(state);
        try { VaultStore.AtomicWrite(paths.State, protector.Protect(plain)); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private async Task<DirectDownloadOutcome> PublishAsync(JobPaths paths, PartialDownload state, string? sha256,
        bool retainCompletion, CancellationToken token)
    {
        if (!state.Complete || state.Length == null) throw new RestartDownloadException();
        if (!File.Exists(paths.Part))
        {
            if (state.PublishedPath == null || !File.Exists(state.PublishedPath) ||
                new FileInfo(state.PublishedPath).Length != state.Length ||
                !StringComparer.OrdinalIgnoreCase.Equals(await Sha256Async(state.PublishedPath, token).ConfigureAwait(false), state.Digest) ||
                (sha256 != null && !StringComparer.OrdinalIgnoreCase.Equals(sha256, state.Digest)))
                throw new RestartDownloadException();
            if (!retainCompletion) File.Delete(paths.State);
            return new(DirectDownloadStatus.Completed, state.PublishedPath);
        }
        AssertOrdinaryPath(paths.Part);
        if (new FileInfo(paths.Part).Length != state.Length) throw new RestartDownloadException();
        var digest = await Sha256Async(paths.Part, token).ConfigureAwait(false);
        if ((sha256 != null && !StringComparer.OrdinalIgnoreCase.Equals(sha256, digest)) ||
            (state.Digest != null && !StringComparer.OrdinalIgnoreCase.Equals(state.Digest, digest)))
            throw new RestartDownloadException();
        // The Internet Zone mark follows the file when moved on the same volume.
        // Do not include the source address or expose temporary signed URLs in the tag.
        if (OperatingSystem.IsWindows())
        {
            try { File.WriteAllText(paths.Part + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
            catch (Exception ex) when (ex is IOException or NotSupportedException)
            {
                throw new IOException("Choose a drive that supports Windows download safety checks.");
            }
        }
        var basename = Path.GetFileNameWithoutExtension(paths.Destination);
        var extension = Path.GetExtension(paths.Destination);
        for (var index = 0; index < 1000; index++)
        {
            token.ThrowIfCancellationRequested();
            var candidate = index == 0 ? paths.Destination : Path.Combine(paths.Folder, $"{basename} ({index}){extension}");
            if (File.Exists(candidate) || Directory.Exists(candidate)) continue;
            WriteState(paths, state with { PublishedPath = candidate, Digest = digest });
            try { File.Move(paths.Part, candidate, overwrite: false); }
            catch (IOException) when (File.Exists(candidate) || Directory.Exists(candidate)) { continue; }
            if (!retainCompletion) File.Delete(paths.State);
            return new(DirectDownloadStatus.Completed, candidate);
        }
        throw new IOException("There are too many files with that name in the destination.");
    }

    private static async Task<string> Sha256Async(string path, CancellationToken token)
    {
        AssertOrdinaryPath(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
    }

    private static JobPaths GetPaths(DirectDownloadRequest request)
    {
        if (request.JobId == Guid.Empty || !Path.IsPathFullyQualified(request.OutputPath))
            throw new ArgumentException("Choose a full download destination.");
        var output = Path.GetFullPath(request.OutputPath);
        var folder = Path.GetDirectoryName(output);
        var name = Path.GetFileName(output);
        if (folder == null || name.Length == 0 || !StringComparer.Ordinal.Equals(name, DownloadFileName.Sanitize(name)))
            throw new ArgumentException("The selected filename is invalid.");
        var owner = Path.Combine(folder, ".sable-download-" + request.JobId.ToString("N"));
        return new(output, owner + ".part", owner + ".state");
    }

    private static void Discard(JobPaths paths)
    {
        AssertOrdinaryPath(paths.Part);
        AssertOrdinaryPath(paths.State);
        if (File.Exists(paths.Part)) File.Delete(paths.Part);
        if (File.Exists(paths.State)) File.Delete(paths.State);
    }

    private static void AssertOrdinaryPath(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose a download location without file or folder links.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
    }

    private static void AssertFreeSpace(string folder, long remaining)
    {
        if (remaining <= 0 || Path.GetPathRoot(folder) is not { } root) return;
        long available;
        try { available = new DriveInfo(root).AvailableFreeSpace; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return; }
        if (available < remaining) throw new IOException("The destination drive does not have enough free space.");
    }
}
