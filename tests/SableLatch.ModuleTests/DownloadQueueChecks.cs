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
        using (var queue = new DownloadQueue(vault, cache, device, engine))
        {
            queue.SetUnlocked(id, isEnabled: false);
            check(queue.Jobs.Count == 0 && !Directory.Exists(cache) && !Directory.EnumerateFiles(vault).Any(),
                "Disabled Downloads does not create a queue or cache");

            queue.SetUnlocked(id, isEnabled: true);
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
            await Until(() => queue.Jobs.Count(j => j.State == DownloadJobState.Finished) == 2);
            var stateName = Path.Combine(vault, $"downloads-{id:N}.state");
            check(!Encoding.UTF8.GetString(File.ReadAllBytes(stateName)).Contains("private-fixture", StringComparison.Ordinal),
                "The persisted queue protects source URLs on disk");
            await queue.StopForExitAsync();
        }

        using (var reopened = new DownloadQueue(vault, cache, device, engine))
        {
            reopened.SetUnlocked(id, isEnabled: true);
            check(reopened.Jobs.Count == 2 && reopened.Jobs.All(j => j.State == DownloadJobState.Finished) &&
                reopened.DefaultDirectory == destination, "Completed jobs and destination reload after exit");
            var first = reopened.Jobs.First(x => x.Name == "first.txt");
            reopened.Remove(first.Id);
            var freed = reopened.ClearUnusedCache();
            check(freed == 0 && File.Exists(Path.Combine(destination, first.Name)),
                "Removing history and clearing cache leave completed outputs alone");
            reopened.Lock();
            check(reopened.Jobs.Count == 0, "Lock hides a restored queue");
            reopened.SetUnlocked(id, isEnabled: true);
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
