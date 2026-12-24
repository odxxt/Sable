using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using SableLatch.Core;
using SableLatch.Core.Downloads;

internal static class DownloadChecks
{
    public static async Task Run(string directory, IDeviceProtector protector, Action<bool, string> check)
    {
        Directory.CreateDirectory(directory);
        var source = DownloadNetwork.ParseUri("https://downloads.example/file?token=resume-fixture");
        var data = new byte[432_101];
        new Random(2105).NextBytes(data);
        using var fixture = new DownloadFixture(data);
        using var http = new HttpClient(fixture);
        using var engine = new DirectDownloadEngine(protector, http);
        var stages = new ProbeStages();
        var probe = await engine.ProbeAsync(source, default, stages);
        check(stages.Messages.Distinct().Count() >= 3 && stages.Messages.All(m => !m.Contains("resume-fixture")),
            "File inspection reports changing stages without echoing a private link");
        try { _ = await DownloadNetwork.ReadPreviewAsync(new Uri("https://127.0.0.1/thumb"), default); throw new InvalidOperationException(); }
        catch (ArgumentException) { check(true, "Thumbnail fetch rejects private destinations before connecting"); }
        check(await DownloadNetwork.ReadPreviewAsync(new Uri("http://example.com/thumb"), default) == null,
            "Preview requests require secure transport");
        check(probe == new DirectDownloadProbe("fixture.bin", data.LongLength, true), "Direct download probe reports the filename, size and strong validator");

        using (var web = new DownloadFixture(data) { Page = true })
        using (var webClient = new HttpClient(web))
        using (var other = new DirectDownloadEngine(protector, webClient))
        {
            var page = await other.ProbeAsync(new Uri("https://example.com/looks-like-a-file.zip"), default);
            check(!page.IsDownload, "An HTML landing page cannot trigger a clipboard download even with a ZIP suffix");
        }

        var requested = new DirectDownloadRequest(Guid.NewGuid(), source, Path.Combine(directory, "resume.bin"),
            Sha256: Convert.ToHexString(SHA256.HashData(data)));
        using (var stop = new CancellationTokenSource())
        {
            fixture.OnRange = number => { if (number == 2) stop.Cancel(); };
            try
            {
                await engine.RunAsync(requested, null, stop.Token);
                throw new InvalidOperationException("Expected download cancellation.");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        var part = Directory.GetFiles(directory, "*.part").Single();
        var state = Directory.GetFiles(directory, "*.state").Single();
        var confirmed = new FileInfo(part).Length;
        check(confirmed > 0 && confirmed < data.Length &&
            !System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(state)).Contains("resume-fixture", StringComparison.Ordinal),
            "Pausing keeps a partial file and a device-protected progress record");
        fixture.OnRange = null;
        fixture.Requests.Clear();
        using (var changedPart = File.OpenWrite(part)) changedPart.WriteByte((byte)(data[0] ^ 0xff));
        var corrupted = await engine.RunAsync(requested, null, default);
        check(corrupted.Status == DirectDownloadStatus.RestartRequired && fixture.Requests.Count == 0,
            "Resume detects modified partial data before fetching missing bytes");
        using (var restoredPart = File.OpenWrite(part)) restoredPart.WriteByte(data[0]);
        fixture.Tag = "\"changed-representation\"";
        var changed = await engine.RunAsync(requested, null, default);
        check(changed.Status == DirectDownloadStatus.RestartRequired && File.Exists(part) &&
            !File.Exists(requested.OutputPath), "A changed strong validator leaves the partial file and requires explicit restart");
        fixture.Tag = "\"fixture-v1\"";
        fixture.Requests.Clear();
        using (var reopened = new DirectDownloadEngine(protector, http))
        {
            var outcome = await reopened.RunAsync(requested, null, default);
            check(outcome.Status == DirectDownloadStatus.Completed && outcome.OutputPath == requested.OutputPath &&
                File.ReadAllBytes(outcome.OutputPath!).SequenceEqual(data) &&
                fixture.Requests.All(request => request.Start >= confirmed && request.IfRange == "\"fixture-v1\"") &&
                !File.Exists(part) && !File.Exists(state),
                "Resume after reopening uses If-Range, fetches only missing bytes and preserves exact file contents");
            if (OperatingSystem.IsWindows())
                check(File.ReadAllText(outcome.OutputPath + ":Zone.Identifier").Contains("ZoneId=3", StringComparison.Ordinal),
                    "A published Windows download keeps the Internet Zone mark");
        }

        var inconsistent = new DirectDownloadRequest(Guid.NewGuid(), source, Path.Combine(directory, "inconsistent.bin"));
        fixture.WrongRange = true;
        var invalid = await engine.RunAsync(inconsistent, null, default);
        check(invalid.Status == DirectDownloadStatus.RestartRequired && !File.Exists(inconsistent.OutputPath),
            "Inconsistent Content-Range is never treated as a complete file");
        fixture.WrongRange = false;
        var recovered = await engine.RunAsync(inconsistent with { Restart = true }, null, default);
        check(recovered.Status == DirectDownloadStatus.Completed && File.ReadAllBytes(recovered.OutputPath!).SequenceEqual(data),
            "Explicit restart discards an invalid transfer and publishes a complete file");

        var ordinary = new DirectDownloadRequest(Guid.NewGuid(), source, Path.Combine(directory, "ordinary.bin"));
        fixture.UseRanges = false;
        fixture.Requests.Clear();
        File.WriteAllText(ordinary.OutputPath, "keep this file");
        var saved = await engine.RunAsync(ordinary, null, default);
        check(fixture.Requests.Count == 1 && saved.OutputPath == Path.Combine(directory, "ordinary (1).bin") &&
            File.ReadAllText(ordinary.OutputPath) == "keep this file" && File.ReadAllBytes(saved.OutputPath!).SequenceEqual(data),
            "The single connection fallback reuses the full response and never overwrites a name collision");
        var journal = new DirectDownloadRequest(Guid.NewGuid(), source, Path.Combine(directory, "journaled.bin"), RetainCompletion: true);
        var journaled = await engine.RunAsync(journal, null, default);
        fixture.Requests.Clear();
        var replay = await engine.RunAsync(journal, null, default);
        var preservedState = Directory.GetFiles(directory, "*.state").Length == 1;
        engine.Discard(journal);
        check(preservedState && replay == journaled && fixture.Requests.Count == 0 &&
            File.ReadAllBytes(replay.OutputPath!).SequenceEqual(data) && Directory.GetFiles(directory, "*.state").Length == 0,
            "Retained completion recovers the published file without downloading it again or discarding the output");
        fixture.UseRanges = true;
        fixture.DropOneRange = true;
        var dropped = new DirectDownloadRequest(Guid.NewGuid(), source, Path.Combine(directory, "dropped.bin"));
        var retried = await engine.RunAsync(dropped, null, default);
        check(retried.Status == DirectDownloadStatus.Completed && File.ReadAllBytes(retried.OutputPath!).SequenceEqual(data),
            "An interrupted range is retried without committing its incomplete data");
        fixture.DeclaredLength = long.MaxValue;
        var tooLarge = new DirectDownloadRequest(Guid.NewGuid(), source, Path.Combine(directory, "oversized.bin"));
        try
        {
            _ = await engine.RunAsync(tooLarge, null, default);
            throw new InvalidOperationException("Expected insufficient destination space.");
        }
        catch (IOException ex) when (ex.Message.Contains("not have enough free space", StringComparison.Ordinal)) { }
        check(!File.Exists(tooLarge.OutputPath) && Directory.GetFiles(directory, "*.part").Length == 0,
            "The downloader checks destination space before creating a large part");
        fixture.DeclaredLength = null;

        var large = new byte[64 * 1024 * 1024];
        new Random(221).NextBytes(large);
        using var throttling = new DownloadFixture(large) { ThrottleOnce = true };
        using var throttleClient = new HttpClient(throttling);
        using var adaptive = new DirectDownloadEngine(protector, throttleClient);
        var observations = new List<int>();
        var largeJob = new DirectDownloadRequest(Guid.NewGuid(), source, Path.Combine(directory, "adaptive.bin"));
        var adaptiveResult = await adaptive.RunAsync(largeJob, new InlineProgress(value => observations.Add(value.Connections)), default);
        check(observations.First() == 16 && observations.Contains(8) && adaptiveResult.Status == DirectDownloadStatus.Completed &&
            SHA256.HashData(File.ReadAllBytes(adaptiveResult.OutputPath!)).SequenceEqual(SHA256.HashData(large)),
            "The adaptive downloader reduces connections under throttling and publishes the original bytes");
        fixture.ThrottleOnce = true;
        fixture.RetryAfter = TimeSpan.FromMinutes(3);
        var delayed = new DirectDownloadRequest(Guid.NewGuid(), source, Path.Combine(directory, "retry-later.bin"));
        try
        {
            _ = await engine.RunAsync(delayed, null, default);
            throw new InvalidOperationException("Expected the server's Retry-After to defer the download.");
        }
        catch (DirectDownloadNetworkException ex)
        {
            check(ex.RetryAfter == fixture.RetryAfter, "A long Retry-After is passed through without an early request");
        }
        engine.Discard(delayed);

        foreach (var invalidLink in new[] { "http://127.0.0.1/file", "https://[::1]/file", "https://10.1.1.1/file",
            "https://[::ffff:192.168.0.5]/file", "https://user:secret@downloads.example/file", "file:///test" })
        {
            try { _ = DownloadNetwork.ParseUri(invalidLink); throw new InvalidOperationException("Accepted an unsafe download link."); }
            catch (ArgumentException) { }
        }
        fixture.Redirect = new Uri("https://192.168.0.1/private");
        fixture.Requests.Clear();
        try { _ = await engine.ProbeAsync(source, default); throw new InvalidOperationException("Followed a local redirect."); }
        catch (ArgumentException) { }
        check(fixture.Requests.Count == 1, "Direct downloads reject credentials, private addresses and redirects to a private address");
        fixture.Redirect = new Uri("http://downloads.example/plain");
        try { _ = await engine.ProbeAsync(source, default); throw new InvalidOperationException("Followed an insecure redirect."); }
        catch (InvalidDataException) { }
        check(DownloadFileName.Sanitize("CON.txt") == "_CON.txt" && DownloadFileName.Sanitize("entry:tag/one") == "entry_tag_one",
            "Direct downloads reject HTTPS downgrades and normalize filename hazards");
    }

    private sealed class ProbeStages : IProgress<string>
    {
        public List<string> Messages { get; } = [];
        public void Report(string value) => Messages.Add(value);
    }

    private sealed class InlineProgress(Action<DirectDownloadProgress> report) : IProgress<DirectDownloadProgress>
    {
        public void Report(DirectDownloadProgress value) => report(value);
    }

    private sealed class DownloadFixture(byte[] bytes) : HttpMessageHandler
    {
        internal List<(long? Start, string? IfRange)> Requests { get; } = [];
        internal string Tag = "\"fixture-v1\"";
        internal bool Page;
        internal bool UseRanges = true, WrongRange, DropOneRange, ThrottleOnce;
        internal long? DeclaredLength;
        internal TimeSpan RetryAfter;
        internal Uri? Redirect;
        internal Action<int>? OnRange;
        private int dataRanges;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var range = request.Headers.Range?.Ranges.SingleOrDefault();
            var condition = request.Headers.IfRange?.EntityTag?.Tag;
            Requests.Add((range?.From, condition));
            if (Redirect != null)
            {
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = Redirect;
                return Task.FromResult(response);
            }
            if (!UseRanges || range == null || condition != null && condition != Tag)
                return Task.FromResult(Response(HttpStatusCode.OK, new ByteArrayContent(bytes)));
            var from = range.From!.Value;
            var to = range.To!.Value;
            var length = checked((int)(to - from + 1));
            if (to != 0)
            {
                OnRange?.Invoke(++dataRanges);
                cancellationToken.ThrowIfCancellationRequested();
                if (ThrottleOnce)
                {
                    ThrottleOnce = false;
                    var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    limited.Headers.RetryAfter = new RetryConditionHeaderValue(RetryAfter);
                    return Task.FromResult(limited);
                }
            }
            var actual = DropOneRange && to > 0 ? length / 2 : length;
            if (DropOneRange && to > 0) DropOneRange = false;
            var part = Response(HttpStatusCode.PartialContent, new ByteArrayContent(bytes, checked((int)from), actual));
            part.Content.Headers.ContentLength = length;
            var claimedStart = WrongRange && to > 0 ? from + 1 : from;
            part.Content.Headers.ContentRange = new ContentRangeHeaderValue(claimedStart, Math.Max(claimedStart, to), DeclaredLength ?? bytes.LongLength);
            return Task.FromResult(part);
        }

        private HttpResponseMessage Response(HttpStatusCode status, HttpContent content)
        {
            var response = new HttpResponseMessage(status) { Content = content };
            response.Headers.ETag = EntityTagHeaderValue.Parse(Tag);
            if (Page) content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
            else content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = "fixture.bin" };
            return response;
        }
    }
}
