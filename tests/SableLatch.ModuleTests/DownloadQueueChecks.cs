using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using SableLatch.Core.Downloads;
using SableLatch.Desktop;
using SableLatch.Desktop.Downloads;

internal static class DownloadQueueChecks
{
    internal static async Task RunAsync(string root, Action<bool, string> check)
    {
        var home = Path.Combine(root, "download-queue");
        var vault = Directory.CreateDirectory(Path.Combine(home, "vault")).FullName;
        var destination = Directory.CreateDirectory(Path.Combine(home, "destination")).FullName;
        var cache = Path.Combine(home, "cache");
        var id = Guid.NewGuid();
        using var server = new FixtureServer();
        using var client = new HttpClient(server, disposeHandler: false);
        var device = new WindowsDeviceProtector();
        using var engine = new DirectDownloadEngine(device, client);
        var corruptId = Guid.NewGuid();
        var damaged = Path.Combine(vault, $"downloads-{corruptId:N}.state");
        File.WriteAllBytes(damaged, [9, 8, 7, 6]);
        using (var broken = new DownloadQueue(vault, cache, device, engine))
        {
            broken.SetUnlocked(corruptId, isEnabled: true);
            check(broken.QueueError != null && broken.Jobs.Count == 0, "Unreadable queue is reported without starting transfers");
        }
        check(File.ReadAllBytes(damaged).SequenceEqual(new byte[] { 9, 8, 7, 6 }), "Unreadable queue is preserved byte for byte");
        File.Delete(damaged);
        using (var queue = new DownloadQueue(vault, cache, device, engine))
        {
            queue.SetUnlocked(id, isEnabled: false);
            check(queue.Jobs.Count == 0 && !Directory.Exists(cache) && !Directory.EnumerateFiles(vault).Any(),
                "Disabled Downloads does not create a queue or cache");

            queue.SetUnlocked(id, isEnabled: true);
            foreach (var forbidden in new[] { vault, AppContext.BaseDirectory, Directory.CreateDirectory(cache).FullName })
            {
                var refused = false;
                try { queue.DefaultDirectory = forbidden; } catch (InvalidOperationException) { refused = true; }
                check(refused, "Downloads rejects application, cache and vault destinations");
            }
            queue.DefaultDirectory = destination;
            queue.EnqueueDirect(new Uri("https://example.com/first?discarded=private-fixture"), name: "first.txt");
            await server.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(6));
            queue.EnqueueDirect(new Uri("https://example.com/second"), name: "second.txt");
            queue.Lock();
            server.ReleaseFirst.TrySetResult();
            await Until(() => File.Exists(Path.Combine(destination, "first.txt")));
            check(queue.Jobs.Count == 0 && !server.SecondStarted.Task.IsCompleted &&
                File.ReadAllText(Path.Combine(destination, "first.txt")) == "fixture file",
                "An active transfer completes while locked and the next job and details stay hidden");

            queue.SetUnlocked(id, isEnabled: true);
            await server.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(6));
            await Until(() => queue.Jobs.Count == 0);
            check(File.Exists(Path.Combine(destination, "second.txt")), "Finished downloads leave the queue automatically");
            var stateName = Path.Combine(vault, $"downloads-{id:N}.state");
            check(!Encoding.UTF8.GetString(File.ReadAllBytes(stateName)).Contains("private-fixture", StringComparison.Ordinal),
                "The persisted queue protects source URLs on disk");
            queue.SetUnlocked(Guid.NewGuid(), isEnabled: true);
            check(queue.TrySnapshot(out var otherJobs, out _, out var otherFile) && otherJobs.Count == 0 && otherFile == null,
                "A different vault cannot inherit queue entries or completion paths");
            await queue.StopForExitAsync();
        }

        using (var reopened = new DownloadQueue(vault, cache, device, engine))
        {
            reopened.SetUnlocked(id, isEnabled: true);
            check(reopened.Jobs.Count == 0 && reopened.DefaultDirectory == destination,
                "Finished jobs stay out of the queue after exit and the destination is retained");
            var last = Path.Combine(destination, "second.txt");
            reopened.DismissCompletion(Path.Combine(destination, "first.txt"));
            check(reopened.TrySnapshot(out _, out _, out var finished) && finished == last,
                "Only the latest completion remains and a stale click cannot dismiss it");
            var freed = reopened.ClearUnusedCache();
            check(freed == 0 && File.Exists(Path.Combine(destination, "first.txt")),
                "Retiring jobs and clearing cache leave completed outputs alone");
            reopened.Lock();
            check(reopened.TrySnapshot(out var locked, out _, out var hidden) && locked.Count == 0 && hidden == null,
                "Lock hides a restored queue and the completed path");
            reopened.SetUnlocked(id, isEnabled: true);
            reopened.DismissCompletion(last);
            check(reopened.TrySnapshot(out _, out _, out var cleared) && cleared == null && File.Exists(last),
                "Opening a completion clears the notice without affecting the output");
            reopened.EnqueueVideo(new Uri("https://www.youtube.com/watch?v=abcdefghijk"), "clip", "best", null, null, DownloadVideoMode.Fast);
            await Until(() => reopened.Jobs.Any(j => j.Kind == DownloadJobKind.Video && j.State == DownloadJobState.Failed));
            var clip = reopened.Jobs.Single(j => j.Kind == DownloadJobKind.Video);
            var workspace = Path.Combine(cache, "work", clip.Id.ToString("N"));
            var runtime = Directory.CreateDirectory(Path.Combine(workspace, "runtime", "fixture")).FullName;
            File.WriteAllBytes(Path.Combine(runtime, "scratch"), new byte[31]);
            check(reopened.UnusedCacheBytes == 0, "Cache cleanup excludes a failed but recoverable video workspace");
            reopened.Remove(clip.Id);
            check(reopened.UnusedCacheBytes == 31 && reopened.ClearUnusedCache() == 31 &&
                !Directory.Exists(workspace) && File.Exists(Path.Combine(destination, "first.txt")),
                "Confirmed cache cleanup removes the retired runtime tree while keeping completed downloads");
        }
    }

    private static async Task Until(Func<bool> done)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!done()) await Task.Delay(30, limit.Token);
    }

    private sealed class FixtureServer : HttpMessageHandler
    {
        internal TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource SecondStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseFirst { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath == "/first")
            {
                FirstStarted.TrySetResult();
                await ReleaseFirst.Task.WaitAsync(token);
            }
            else SecondStarted.TrySetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent("fixture file"u8.ToArray())
            };
        }
    }
}
