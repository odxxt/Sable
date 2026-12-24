using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using SableLatch.Core.Downloads;

namespace SableLatch.Desktop.Downloads;

internal enum DownloadJobKind { Direct, Video }
internal enum DownloadJobState { Queued, Downloading, Stopping, Paused, RestartRequired, Waiting, Finished, Failed }

internal sealed record DownloadJob
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public DownloadJobKind Kind { get; init; }
    public DownloadJobState State { get; set; } = DownloadJobState.Queued;
    public string Url { get; set; } = "";
    public string Name { get; init; } = "";
    public string Destination { get; init; } = "";
    public string? OutputPath { get; set; }
    public string? Sha256 { get; init; }
    public string? QualityId { get; init; }
    public TimeSpan? From { get; init; }
    public TimeSpan? To { get; init; }
    public DownloadVideoMode Mode { get; init; }
    public bool Restart { get; set; }
    public long Received { get; set; }
    public long Total { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public int Streams { get; set; }
    public long Speed { get; set; }
    public double? Fraction { get; set; }
    public string? Stage { get; set; }
    public string? Error { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttempt { get; set; }
    public DateTimeOffset? RetryNotBefore { get; set; }
}

internal sealed class DownloadQueue(string vaultDirectory, string cacheDirectory, IDeviceProtector protector,
    DirectDownloadEngine? engine = null) : IDisposable
{
    private sealed class Snapshot
    {
        public Snapshot() { }
        public int Format { get; set; } = 1;
        public Guid Vault { get; set; }
        public string? Directory { get; set; }
        // Keep just the latest completion in the protected per-vault snapshot.
        public string? LastCompletedFile { get; set; }
        public List<DownloadJob> Jobs { get; set; } = [];
        public HashSet<Guid> RetiredWorkspaces { get; set; } = [];
    }

    private const int MaxStateBytes = 1024 * 1024;
    private readonly object gate = new();
    private readonly DirectDownloadEngine direct = engine ?? new(protector);
    private readonly string vaultRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(vaultDirectory));
    private readonly string work = Path.Combine(cacheDirectory, "work");
    private Snapshot? state;
    private string? statePath;
    private string? queueError;
    private TaskCompletionSource unlock = NewUnlockSignal();
    private CancellationTokenSource? stop;
    private Task? worker;
    private DownloadJob? active;
    private CancellationTokenSource? retryWake;
    private bool unlocked, enabled, disposed;

    public DownloadVideoTools Tools { get; } = new(Path.Combine(cacheDirectory, "tools"));
    private DownloadVideoEngine? video;
    public DownloadVideoEngine Video => video ??= new(Tools);

    public string? QueueError { get { lock (gate) return unlocked ? queueError : null; } }

    public IReadOnlyList<DownloadJob> Jobs
    {
        get
        {
            lock (gate) return unlocked && enabled && state != null ? state.Jobs.Select(x => x with { }).ToArray() : [];
        }
    }

    // A queue save or workspace cleanup may hold the lock. A visual refresh can
    // skip a frame instead of blocking input on the UI thread.
    internal bool TrySnapshot(out IReadOnlyList<DownloadJob> jobs, out string? error, out string? completedFile)
    {
        jobs = [];
        completedFile = null;
        error = null;
        if (!Monitor.TryEnter(gate)) return false;
        try
        {
            jobs = Jobs;
            error = QueueError;
            if (enabled && unlocked) completedFile = state?.LastCompletedFile;
            return true;
        }
        finally { Monitor.Exit(gate); }
    }

    internal void DismissCompletion(string shown)
    {
        lock (gate)
        {
            var queue = RequireQueue();
            if (queue.LastCompletedFile != shown) return;
            queue.LastCompletedFile = null;
            try { Save(); } catch { queue.LastCompletedFile = shown; throw; }
        }
    }

    public string DefaultDirectory
    {
        get { lock (gate) return RequireQueue().Directory ?? WindowsDownloadsFolder.Get(); }
        set
        {
            lock (gate)
            {
                var queue = RequireQueue();
                var path = ValidateDestination(value);
                var old = queue.Directory;
                queue.Directory = path;
                try { Save(); } catch { queue.Directory = old; throw; }
            }
        }
    }

    public void SetUnlocked(Guid vault, bool isEnabled)
    {
        lock (gate)
        {
            if (disposed) return;
            unlocked = true;
            // Never expose or wake a previous vault's queue during a session change.
            if (!isEnabled || vault == Guid.Empty || (state?.Vault != vault && active != null))
            {
                Disable();
                queueError = !isEnabled ? null : vault == Guid.Empty
                    ? "The download queue needs an unlocked vault."
                    : "Wait for the previous download to stop.";
                return;
            }
            enabled = true;
            unlock.TrySetResult();
            if (state?.Vault != vault)
            {
                state = null;
                statePath = Path.Combine(vaultRoot, $"downloads-{vault:N}.state");
                try
                {
                    state = Load(vault);
                    queueError = null;
                }
                catch (Exception ex) when (IsStorageError(ex))
                {
                    queueError = "Could not open the saved download queue on this Windows account. The original record was kept.";
                    return;
                }
            }
            Pump();
        }
    }

    public void Lock()
    {
        lock (gate)
        {
            unlocked = false;
            CancelRetryWake();
            if (unlock.Task.IsCompleted) unlock = NewUnlockSignal();
            if (active == null) state = null;
        }
    }

    public void Disable()
    {
        lock (gate)
        {
            enabled = false;
            CancelRetryWake();
            stop?.Cancel();
            if (active == null) state = null;
        }
    }

    public Task<DirectDownloadProbe> ProbeDirectAsync(Uri source, CancellationToken token, IProgress<string>? status = null)
    {
        lock (gate) _ = RequireQueue();
        return direct.ProbeAsync(source, token, status);
    }

    public Guid EnqueueDirect(Uri source, string? expectedSha256 = null, string? name = null, bool allowHttp = false)
    {
        source = DownloadNetwork.ParseUri(source.AbsoluteUri);
        RequireTransport(source, allowHttp);
        if (!string.IsNullOrWhiteSpace(expectedSha256) &&
            (expectedSha256.Length != 64 || !expectedSha256.All(Uri.IsHexDigit)))
            throw new ArgumentException("Enter a SHA-256 checksum using 64 hexadecimal characters.");
        var title = DownloadFileName.Sanitize(name ?? Path.GetFileName(source.AbsolutePath));
        return Enqueue(new()
        {
            Kind = DownloadJobKind.Direct, Url = source.AbsoluteUri, Name = title,
            Destination = DefaultDirectory, Sha256 = string.IsNullOrWhiteSpace(expectedSha256) ? null : expectedSha256
        });
    }

    public Guid EnqueueVideo(Uri source, string name, string qualityId, TimeSpan? from, TimeSpan? to, DownloadVideoMode mode)
    {
        source = DownloadNetwork.ParseUri(source.AbsoluteUri);
        RequireTransport(source, false);
        if ((from.HasValue != to.HasValue) || from < TimeSpan.Zero || (from.HasValue && to <= from))
            throw new ArgumentException("Choose valid From and To times.");
        return Enqueue(new()
        {
            Kind = DownloadJobKind.Video, Url = source.AbsoluteUri, Name = DownloadFileName.Sanitize(name),
            Destination = DefaultDirectory, QualityId = qualityId, From = from, To = to, Mode = mode
        });
    }

    private Guid Enqueue(DownloadJob job)
    {
        lock (gate)
        {
            var queue = RequireQueue();
            _ = ValidateDestination(job.Destination);
            if (queue.Jobs.Count >= 100) throw new InvalidOperationException("Remove a queue entry before adding more downloads.");
            queue.Jobs.Add(job);
            try { Save(); } catch { queue.Jobs.Remove(job); throw; }
            Pump();
            return job.Id;
        }
    }

    public void Pause(Guid id)
    {
        lock (gate)
        {
            var job = Get(id);
            if (job == active)
            {
                job.State = DownloadJobState.Stopping;
                job.Stage = "Stopping…";
                stop?.Cancel();
            }
            else if (job.State is DownloadJobState.Queued or DownloadJobState.Waiting)
            {
                job.State = DownloadJobState.Paused;
                job.Stage = null;
                Save();
            }
        }
    }

    public void Resume(Guid id)
    {
        lock (gate)
        {
            var job = Get(id);
            if (job.State is not (DownloadJobState.Paused or DownloadJobState.Waiting or DownloadJobState.Failed)) return;
            EnsureRetryReady(job);
            MoveToQueue(job);
        }
    }

    public void Restart(Guid id)
    {
        lock (gate)
        {
            var job = Get(id);
            if (job == active || job.State == DownloadJobState.Finished) return;
            EnsureRetryReady(job);
            if (job.Kind == DownloadJobKind.Video)
            {
                using var lease = OpenWorkspaceLease(job.Id);
                ClearOwnedWorkspace(job.Id);
            }
            job.Restart = job.Kind == DownloadJobKind.Direct;
            job.Received = job.Total = job.Speed = 0;
            job.Fraction = null;
            MoveToQueue(job);
        }
    }

    public void Remove(Guid id)
    {
        lock (gate)
        {
            var job = Get(id);
            if (job == active) throw new InvalidOperationException("Pause this download before removing it.");
            if (job.Kind == DownloadJobKind.Direct && job.State != DownloadJobState.Finished)
                direct.Discard(DirectRequest(job));
            else if (job.Kind == DownloadJobKind.Video && Directory.Exists(Workspace(job.Id)))
                RequireQueue().RetiredWorkspaces.Add(job.Id);
            RequireQueue().Jobs.Remove(job);
            Save();
        }
    }

    public void StartNext(Guid id)
    {
        lock (gate)
        {
            var job = Get(id);
            if (job.State != DownloadJobState.Queued) return;
            var jobs = RequireQueue().Jobs;
            jobs.Remove(job);
            jobs.Insert(0, job);
            Save();
            Pump();
        }
    }

    public void ReplaceLink(Guid id, Uri source, bool allowHttp = false)
    {
        lock (gate)
        {
            var job = Get(id);
            if (job == active || job.Kind != DownloadJobKind.Direct || job.State == DownloadJobState.Finished)
                throw new InvalidOperationException("Pause the direct download before replacing its link.");
            source = DownloadNetwork.ParseUri(source.AbsoluteUri);
            RequireTransport(source, allowHttp);
            if (source.IdnHost.Equals(new Uri(job.Url).IdnHost, StringComparison.OrdinalIgnoreCase))
                EnsureRetryReady(job);
            job.Url = source.AbsoluteUri;
            MoveToQueue(job);
        }
    }

    private static void RequireTransport(Uri source, bool allowHttp)
    {
        if (source.Scheme != Uri.UriSchemeHttps && (source.Scheme != Uri.UriSchemeHttp || !allowHttp))
            throw new InvalidOperationException("Use HTTPS or explicitly confirm the HTTP download.");
    }

    private static void EnsureRetryReady(DownloadJob job)
    {
        if (job.RetryNotBefore > DateTimeOffset.UtcNow)
            throw new InvalidOperationException("This server asked Sable to wait before retrying.");
    }

    private void MoveToQueue(DownloadJob job)
    {
        job.State = DownloadJobState.Queued;
        job.Stage = job.Error = null;
        job.Attempts = 0;
        job.NextAttempt = job.RetryNotBefore = null;
        Save();
        Pump();
    }

    private void Pump()
    {
        CancelRetryWake();
        if (disposed || !unlocked || !enabled || active != null || state == null || queueError != null) return;
        var now = DateTimeOffset.UtcNow;
        var job = state.Jobs.FirstOrDefault(x => x.State == DownloadJobState.Queued ||
            x.State == DownloadJobState.Waiting && x.NextAttempt <= now);
        if (job == null)
        {
            var next = state.Jobs.Where(x => x.State == DownloadJobState.Waiting && x.NextAttempt > now)
                .Select(x => x.NextAttempt).Min();
            if (next.HasValue)
            {
                retryWake = new();
                _ = RetryAfterAsync(next.Value, retryWake.Token);
            }
            return;
        }
        job.NextAttempt = job.RetryNotBefore = null;
        job.State = DownloadJobState.Downloading;
        job.Stage = "Preparing…";
        job.Error = null;
        job.Speed = 0;
        try { Save(); }
        catch (Exception ex) when (IsStorageError(ex))
        {
            job.State = DownloadJobState.Paused;
            queueError = "Could not save the download queue. Reopen Sable after checking folder access.";
            return;
        }
        active = job;
        stop = new();
        var token = stop.Token;
        worker = Task.Run(() => PerformAsync(job, token));
    }

    private async Task PerformAsync(DownloadJob job, CancellationToken token)
    {
        var result = DownloadJobState.Failed;
        string? output = null, error = null;
        TimeSpan? retry = null, retryAfter = null;
        try
        {
            _ = ValidateDestination(job.Destination);
            if (job.Kind == DownloadJobKind.Direct)
            {
                // Reset is a one-time explicit choice. Checkpoint it before the transfer resumes.
                var request = DirectRequest(job);
                if (request.Restart)
                {
                    direct.Discard(request with { Restart = false });
                    lock (gate) { job.Restart = false; Save(); }
                    request = request with { Restart = false };
                }
                var completed = await direct.RunAsync(request,
                    new ReportTo<DirectDownloadProgress>(p => UpdateProgress(job, p)), token).ConfigureAwait(false);
                if (completed.Status == DirectDownloadStatus.RestartRequired)
                {
                    result = DownloadJobState.RestartRequired;
                    error = "The server no longer verifies the partial file. Restart from zero or replace the link.";
                }
                else output = completed.OutputPath;
            }
            else
            {
                using var lease = OpenWorkspaceLease(job.Id);
                var folder = EnsureWorkspace(job.Id);
                var request = new DownloadVideoRequest(new Uri(job.Url), job.QualityId ?? "",
                    job.From, job.To, job.Mode, folder, job.Destination);
                output = await Video.RunAsync(request,
                    new ReportTo<DownloadVideoProgress>(p => UpdateProgress(job, p)), token, WaitForUnlockAsync).ConfigureAwait(false);
            }
            if (output != null) result = DownloadJobState.Finished;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            result = DownloadJobState.Paused;
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or OperationCanceledException)
        {
            result = DownloadJobState.Waiting;
            error = "The server or network interrupted the download. You can retry.";
            retryAfter = (ex as DirectDownloadNetworkException)?.RetryAfter;
            if (job.Kind == DownloadJobKind.Direct && job.Attempts < 3 &&
                (retryAfter == null || retryAfter <= TimeSpan.FromMinutes(5)))
                retry = TimeSpan.FromSeconds(3 * (1 << job.Attempts));
        }
        catch (DownloadVideoRestartRequiredException)
        {
            result = DownloadJobState.RestartRequired;
            error = "This source cannot resume the partial clip. Restart from zero to continue.";
        }
        catch (Exception ex) when (IsStorageError(ex) || ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            result = DownloadJobState.Failed;
            error = job.Kind == DownloadJobKind.Video
                ? "Could not finish the video. Check the link, format, and video tools, then retry."
                : "Could not save this file. Check the link, destination, and free space, then retry.";
        }
        finally
        {
            lock (gate)
            {
                job.State = result;
                job.OutputPath = output;
                job.Stage = null;
                job.Speed = 0;
                job.Error = error;
                if (job.Kind == DownloadJobKind.Video && result == DownloadJobState.Finished)
                    state?.RetiredWorkspaces.Add(job.Id);
                if (retryAfter is { } minimum && minimum > TimeSpan.Zero)
                {
                    var now = DateTimeOffset.UtcNow;
                    job.RetryNotBefore = minimum >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now.Add(minimum);
                }
                if (retry is { } delay)
                {
                    job.Attempts++;
                    var local = DateTimeOffset.UtcNow.Add(delay);
                    job.NextAttempt = job.RetryNotBefore > local ? job.RetryNotBefore : local;
                }
                try
                {
                    if (result == DownloadJobState.Finished && state != null)
                    {
                        state.Jobs.Remove(job);
                        state.LastCompletedFile = output;
                    }
                    Save();
                    if (result == DownloadJobState.Finished) CleanupCompleted(job);
                }
                catch (Exception ex) when (IsStorageError(ex))
                {
                    queueError = "Could not save the latest queue status. Completed files were kept.";
                }
                stop?.Dispose();
                stop = null;
                active = null;
                if (!unlocked || !enabled) state = null;
                Pump();
            }
        }
    }

    private void CleanupCompleted(DownloadJob job)
    {
        // Only retire the partial completion record after the queue has persisted completion.
        try
        {
            if (job.Kind == DownloadJobKind.Direct)
            {
                direct.Discard(DirectRequest(job));
            }
            else
            {
                using var lease = OpenWorkspaceLease(job.Id);
                ClearOwnedWorkspace(job.Id);
                if (state?.RetiredWorkspaces.Remove(job.Id) == true) Save();
            }
        }
        catch (Exception ex) when (IsStorageError(ex) || ex is InvalidOperationException) { }
    }

    private void CancelRetryWake()
    {
        retryWake?.Cancel();
        retryWake?.Dispose();
        retryWake = null;
    }

    private async Task RetryAfterAsync(DateTimeOffset when, CancellationToken token)
    {
        try
        {
            var delay = when - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token).ConfigureAwait(false);
            lock (gate) { if (!token.IsCancellationRequested) Pump(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task WaitForUnlockAsync(CancellationToken token)
    {
        while (true)
        {
            Task waiting;
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                if (unlocked && enabled && !disposed) return;
                waiting = unlock.Task;
            }
            await waiting.WaitAsync(token).ConfigureAwait(false);
        }
    }

    private void UpdateProgress(DownloadJob job, DirectDownloadProgress p)
    {
        lock (gate)
        {
            if (job.State != DownloadJobState.Downloading) return;
            job.Received = p.BytesReceived;
            job.Total = p.TotalBytes ?? 0;
            job.Streams = p.Connections;
            job.Speed = (long)Math.Max(0, p.BytesPerSecond);
            job.Stage = "Downloading";
        }
    }

    private void UpdateProgress(DownloadJob job, DownloadVideoProgress p)
    {
        lock (gate)
        {
            if (job.State != DownloadJobState.Downloading) return;
            job.Stage = p.Stage;
            job.Fraction = p.Fraction;
        }
    }

    private Snapshot RequireQueue()
    {
        if (!unlocked || !enabled || disposed) throw new InvalidOperationException("Unlock Sable with Downloads enabled to view its queue.");
        if (queueError != null || state == null) throw new InvalidOperationException(queueError ?? "Downloads is unavailable.");
        return state;
    }

    private DownloadJob Get(Guid id) => RequireQueue().Jobs.FirstOrDefault(x => x.Id == id)
        ?? throw new InvalidOperationException("This download is no longer in the queue.");

    private DirectDownloadRequest DirectRequest(DownloadJob job) =>
        new(job.Id, new Uri(job.Url), Path.Combine(ValidateDestination(job.Destination), DownloadFileName.Sanitize(job.Name)),
            job.Restart, job.Sha256, RetainCompletion: true);

    private Snapshot Load(Guid vault)
    {
        if (statePath == null || !File.Exists(statePath)) return new() { Vault = vault };
        CheckPlainPath(statePath);
        if (new FileInfo(statePath).Length > MaxStateBytes) throw new InvalidDataException("Download state exceeds the limit.");
        var plaintext = protector.Unprotect(File.ReadAllBytes(statePath));
        try
        {
            var loaded = Codec.Decode<Snapshot>(plaintext);
            if (loaded.Format != 1 || loaded.Vault != vault || loaded.Jobs == null || loaded.RetiredWorkspaces == null ||
                loaded.Jobs.Count > 100 || loaded.RetiredWorkspaces.Count > 500 ||
                loaded.Jobs.GroupBy(j => j.Id).Any(g => g.Key == Guid.Empty || g.Count() > 1))
                throw new InvalidDataException("Invalid download state.");
            foreach (var job in loaded.Jobs)
            {
                if (!Enum.IsDefined(job.Kind) || !Enum.IsDefined(job.State) || job.Attempts is < 0 or > 3)
                    throw new InvalidDataException("Invalid download state.");
                if (job.State is DownloadJobState.Downloading or DownloadJobState.Stopping)
                    job.State = DownloadJobState.Paused;
                job.Speed = 0;
                job.Stage = null;
            }
            loaded.Jobs.RemoveAll(job => job.State == DownloadJobState.Finished);
            return loaded;
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private void Save()
    {
        if (statePath == null || state == null) return;
        CheckPlainPath(statePath);
        var bytes = Codec.Encode(state);
        if (bytes.Length > MaxStateBytes - 4096) throw new InvalidDataException("The download queue is too large.");
        var temp = statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var wrapped = protector.Protect(bytes);
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(wrapped);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, statePath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            File.Delete(temp);
        }
    }

    private string ValidateDestination(string input)
    {
        if (!Path.IsPathFullyQualified(input)) throw new ArgumentException("Enter a full path to an existing folder.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException("The download folder does not exist.");
        if (Under(full, vaultRoot) || Under(full, Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)) ||
            Under(full, Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheDirectory))))
            throw new InvalidOperationException("Choose a folder outside the vault, Sable application, and Downloads cache.");
        CheckPlainPath(full);
        return full;
    }

    private static bool Under(string path, string root) => path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private string Workspace(Guid id) => Path.Combine(work, id.ToString("N"));

    private FileStream OpenWorkspaceLease(Guid id)
    {
        var path = Workspace(id) + ".lease";
        CheckPlainPath(path);
        Directory.CreateDirectory(work);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
    }

    private string EnsureWorkspace(Guid id)
    {
        var path = Workspace(id);
        CheckPlainPath(path);
        if (!Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
            using var marker = new FileStream(Path.Combine(path, "sable-owned"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            marker.Write(id.ToByteArray());
        }
        if (!OwnsWorkspace(id)) throw new IOException("The video workspace could not be verified.");
        return path;
    }

    private bool OwnsWorkspace(Guid id)
    {
        if (id == Guid.Empty) return false;
        var marker = Path.Combine(Workspace(id), "sable-owned");
        CheckPlainPath(marker);
        return File.Exists(marker) && new FileInfo(marker).Length == 16 &&
            new Guid(File.ReadAllBytes(marker)) == id;
    }

    private static void CheckPlainPath(string path)
    {
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
        {
            if (Path.Exists(part) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Sable Downloads cannot write through a linked folder or file.");
        }
    }

    private long WalkOwnedWorkspace(Guid id, bool delete)
    {
        if (!OwnsWorkspace(id)) return 0;
        var root = Workspace(id);
        var marker = Path.Combine(root, "sable-owned");
        long bytes = 0;
        var folders = new List<string>();
        var files = new List<string>();
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        while (pending.TryPop(out var entry))
        {
            CheckPlainPath(entry.Path);
            folders.Add(entry.Path);
            foreach (var path in Directory.EnumerateFileSystemEntries(entry.Path))
            {
                if (files.Count + folders.Count + pending.Count >= 10_000 || entry.Depth >= 16)
                    throw new IOException("Too many files in the video workspace.");
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked file in a video workspace.");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (entry.Depth == 0 && Path.GetFileName(path) != "runtime")
                        throw new IOException("Unexpected subfolder in a video workspace.");
                    pending.Push((path, entry.Depth + 1));
                }
                else if (path != marker) files.Add(path);
            }
        }
        foreach (var file in files)
        {
            CheckPlainPath(file);
            bytes = checked(bytes + new FileInfo(file).Length);
        }
        if (delete)
        {
            foreach (var file in files)
            {
                CheckPlainPath(file);
                File.Delete(file);
            }
            CheckPlainPath(marker);
            File.Delete(marker);
            for (var i = folders.Count - 1; i >= 0; i--)
            {
                CheckPlainPath(folders[i]);
                Directory.Delete(folders[i]);
            }
        }
        return bytes;
    }

    private void ClearOwnedWorkspace(Guid id)
    {
        if (Directory.Exists(Workspace(id)) && !OwnsWorkspace(id))
            throw new IOException("The video workspace could not be verified.");
        _ = WalkOwnedWorkspace(id, true);
    }

    public long UnusedCacheBytes
    {
        get
        {
            lock (gate)
            {
                var snapshot = RequireQueue();
                long total = 0;
                foreach (var id in snapshot.RetiredWorkspaces.Where(x => x != active?.Id &&
                    !snapshot.Jobs.Any(j => j.Id == x && j.State != DownloadJobState.Finished)))
                {
                    try { total += WalkOwnedWorkspace(id, false); }
                    catch (Exception ex) when (IsStorageError(ex)) { }
                }
                return total;
            }
        }
    }

    public long ClearUnusedCache()
    {
        lock (gate)
        {
            var snapshot = RequireQueue();
            long total = 0;
            foreach (var id in snapshot.RetiredWorkspaces.ToArray())
            {
                if (id == active?.Id || snapshot.Jobs.Any(j => j.Id == id && j.State != DownloadJobState.Finished)) continue;
                try
                {
                    using var lease = OpenWorkspaceLease(id);
                    total += WalkOwnedWorkspace(id, true);
                    if (!Directory.Exists(Workspace(id))) snapshot.RetiredWorkspaces.Remove(id);
                }
                catch (Exception ex) when (IsStorageError(ex)) { }
            }
            Save();
            return total;
        }
    }

    public async Task StopForExitAsync()
    {
        Task? pending;
        lock (gate)
        {
            enabled = unlocked = false;
            CancelRetryWake();
            stop?.Cancel();
            pending = worker;
        }
        if (pending != null) await pending.ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            enabled = unlocked = false;
            CancelRetryWake();
            stop?.Cancel();
            if (active == null) { state = null; direct.Dispose(); }
            else _ = worker!.ContinueWith(_ => direct.Dispose(), TaskScheduler.Default);
        }
    }

    private static bool IsStorageError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or InvalidDataException or JsonException or CryptographicException or ArgumentException or OverflowException;
    private static TaskCompletionSource NewUnlockSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private sealed class ReportTo<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
}

internal static class WindowsDownloadsFolder
{
    private static readonly Guid Downloads = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, IntPtr token, out IntPtr path);

    internal static string Get()
    {
        var result = SHGetKnownFolderPath(in Downloads, 0, IntPtr.Zero, out var path);
        try
        {
            if (result >= 0 && Marshal.PtrToStringUni(path) is { Length: > 0 } known) return known;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
        finally { if (path != IntPtr.Zero) Marshal.FreeCoTaskMem(path); }
    }
}
