using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace SableLatch.Desktop.Downloads;

// A private HTTPS tunnel for this job's child processes. It never terminates TLS.
internal sealed class DownloadVideoProxy : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly SemaphoreSlim slots = new(12);
    private readonly ConcurrentDictionary<int, Task> sessions = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private readonly Task acceptLoop;
    private int nextSession;

    private readonly IProgress<string>? inspection;
    private int connected;

    internal DownloadVideoProxy(IProgress<string>? inspection = null)
    {
        this.inspection = inspection;
        listener.Server.ExclusiveAddressUse = true;
        listener.Start(backlog: 12);
        Address = $"http://sable:{secret}@127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        acceptLoop = AcceptAsync();
    }

    internal string Address { get; }

    private async Task AcceptAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(lifetime.Token).ConfigureAwait(false);
                if (!slots.Wait(0)) { client.Dispose(); continue; }
                var id = Interlocked.Increment(ref nextSession);
                var relay = RelayAsync(client, lifetime.Token);
                sessions[id] = relay;
                _ = relay.ContinueWith(_ =>
                {
                    sessions.TryRemove(id, out var _);
                    slots.Release();
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (SocketException) when (lifetime.IsCancellationRequested) { }
    }

    private async Task RelayAsync(TcpClient client, CancellationToken stop)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                var input = client.GetStream();
                var header = await ReadHeaderAsync(input, timeout.Token).ConfigureAwait(false);
                var separator = "\r\n";
                var lines = header.Split(separator, StringSplitOptions.None);
                var fields = lines[0].Split(' ');
                if (fields.Length != 3 || fields[0] != "CONNECT" || fields[2] is not ("HTTP/1.0" or "HTTP/1.1") ||
                    !fields[1].EndsWith(":443", StringComparison.Ordinal))
                {
                    await RespondAsync(input, "403 Forbidden", timeout.Token).ConfigureAwait(false);
                    return;
                }
                var expected = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("sable:" + secret));
                var token = lines.Skip(1).FirstOrDefault(line => line.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase));
                if (token == null || !CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(token["Proxy-Authorization:".Length..].Trim()), Encoding.ASCII.GetBytes(expected)))
                {
                    await RespondAsync(input, "407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"sable\"", timeout.Token)
                        .ConfigureAwait(false);
                    return;
                }
                var host = fields[1][..^4].ToLowerInvariant();
                if (!IsMediaHost(host))
                {
                    await RespondAsync(input, "403 Forbidden", timeout.Token).ConfigureAwait(false);
                    return;
                }
                var addresses = await Dns.GetHostAddressesAsync(host, timeout.Token).ConfigureAwait(false);
                using var target = await ConnectAsync(addresses, timeout.Token).ConfigureAwait(false);
                if (inspection != null)
                {
                    if (Interlocked.Increment(ref connected) == 1) inspection.Report("Reading the video page…");
                    else if (host.EndsWith(".googlevideo.com", StringComparison.Ordinal) || host.EndsWith(".vimeocdn.com", StringComparison.Ordinal))
                        inspection.Report("Checking media streams…");
                    else inspection.Report("Fetching video information…");
                }
                await RespondAsync(input, "200 Connection Established", timeout.Token).ConfigureAwait(false);
                using var ioStop = CancellationTokenSource.CreateLinkedTokenSource(stop);
                var output = target.GetStream();
                var send = input.CopyToAsync(output, ioStop.Token);
                var receive = output.CopyToAsync(input, ioStop.Token);
                await Task.WhenAny(send, receive).ConfigureAwait(false);
                await ioStop.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(send, receive).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or InvalidDataException) { }
        }
    }

    private static async Task<string> ReadHeaderAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[8192];
        var size = 0;
        while (size < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(size), ct).ConfigureAwait(false);
            if (count == 0) break;
            size += count;
            if (size >= 4 && buffer.AsSpan(size - 4, 4).SequenceEqual("\r\n\r\n"u8))
                return Encoding.ASCII.GetString(buffer, 0, size);
        }
        throw new InvalidDataException("Invalid HTTPS proxy negotiation.");
    }

    private static Task RespondAsync(Stream stream, string status, CancellationToken ct) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n\r\n"), ct).AsTask();

    private static async Task<TcpClient> ConnectAsync(IPAddress[] addresses, CancellationToken ct)
    {
        foreach (var address in addresses.Where(IsPublicAddress).OrderBy(ip => ip.AddressFamily != AddressFamily.InterNetwork))
        {
            var client = new TcpClient(address.AddressFamily);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                await client.ConnectAsync(address, 443, timeout.Token).ConfigureAwait(false);
                return client;
            }
            catch (Exception error) when (error is SocketException or OperationCanceledException)
            {
                client.Dispose();
                ct.ThrowIfCancellationRequested();
            }
        }
        throw new IOException("The video endpoint did not resolve to a permitted address.");
    }

    internal static bool IsMediaHost(string host)
    {
        if (Uri.CheckHostName(host) != UriHostNameType.Dns || host.EndsWith('.')) return false;
        foreach (var suffix in new[] { "youtube.com", "youtube-nocookie.com", "googlevideo.com", "ytimg.com", "vimeo.com", "vimeocdn.com" })
            if (host == suffix || host.EndsWith("." + suffix, StringComparison.Ordinal)) return true;
        return host is "youtubei.googleapis.com" or "vod-progressive.akamaized.net" or "vod-adaptive.akamaized.net";
    }

    internal static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (b.Length == 4)
        {
            return b[0] is > 0 and < 224 and not (10 or 127) &&
                !(b[0] == 100 && b[1] is >= 64 and <= 127) &&
                !(b[0] == 169 && b[1] == 254) &&
                !(b[0] == 172 && b[1] is >= 16 and <= 31) &&
                !(b[0] == 192 && (b[1] == 168 || b[1] == 0 || b[1] == 88 && b[2] == 99)) &&
                !(b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100)) &&
                !(b[0] == 203 && b[1] == 0 && b[2] == 113);
        }
        // Public global unicast only. Exclude 6to4, Teredo and documentation space.
        return b[0] is >= 0x20 and <= 0x3f && !(b[0] == 0x20 &&
            (b[1] == 0x02 || b[1] == 0x01 && (b[2] == 0 || b[2] == 0x0d && b[3] == 0xb8)));
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        listener.Stop();
        await acceptLoop.ConfigureAwait(false);
        await Task.WhenAll(sessions.Values).ConfigureAwait(false);
        lifetime.Dispose();
    }
}
