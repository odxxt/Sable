using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SableLatch.Core.Downloads;

public static class DownloadNetwork
{
    internal const int MaxStreams = 16;
    public static Uri ParseUri(string text)
    {
        if (text.Length > 8192 || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri))
            throw new ArgumentException("Enter a complete HTTP or HTTPS download link.");
        return Validate(uri);
    }

    internal static Uri Validate(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.AbsoluteUri.Length > 8192 || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.Port is < 1 or > 65535)
            throw new ArgumentException("Use an HTTP or HTTPS link without credentials in the address.");
        var host = uri.IdnHost.Trim('.', '[', ']');
        if (uri.IsLoopback || (IPAddress.TryParse(host, out var address)
            ? !IsPublicAddress(address)
            : !host.Contains('.') || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("This link points to a local or private network address.");
        return uri.Fragment.Length == 0 ? uri : new UriBuilder(uri) { Fragment = "" }.Uri;
    }

    // Preview requests share the same public-address checks as downloads. No redirects,
    // ambient credentials, cookies or disk cache. Bound both declared and actual bytes.
    public static async Task<byte[]?> ReadPreviewAsync(Uri image, CancellationToken token)
    {
        if (Validate(image).Scheme != "https") return null;
        using var client = CreateClient();
        client.MaxResponseContentBufferSize = 524288;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var response = await client.GetAsync(image, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType is not ("image/jpeg" or "image/png"))
            return null;
        return await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
    }

    internal static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(3),
            MaxConnectionsPerServer = MaxStreams,
            ConnectCallback = ConnectPublicEndpoint
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static async ValueTask<Stream> ConnectPublicEndpoint(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, token).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(address => !IsPublicAddress(address)))
            throw new HttpRequestException("The download host does not resolve to a public address.");
        SocketException? failure = null;
        foreach (var address in addresses)
        {
            // Connect to the address already checked above, so the host cannot change between DNS and connect.
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, endpoint.Port, token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex) { failure = ex; socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("Could not connect to the download host.", failure);
    }

    private static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
            return b[0] is not (0 or 10 or 127) && b[0] < 224 &&
                !(b[0] == 100 && b[1] is >= 64 and <= 127) &&
                !(b[0] == 169 && b[1] == 254) && !(b[0] == 172 && b[1] is >= 16 and <= 31) &&
                !(b[0] == 192 && (b[1] == 168 || b[1] == 0 && b[2] is 0 or 2 || b[1] == 88 && b[2] == 99)) &&
                !(b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100)) &&
                !(b[0] == 203 && b[1] == 0 && b[2] == 113);
        // Only global IPv6 unicast. Exclude transition, documentation and other
        // special assignments that can route to embedded or non-public endpoints.
        return address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId == 0 &&
            (b[0] & 0xE0) == 0x20 &&
            !(b[0] == 0x20 && (b[1] == 2 || b[1] == 1 && (b[2] < 2 || b[2] == 0x0D && b[3] == 0xB8))) &&
            !(b[0] == 0x3F && b[1] == 0xFF);
    }
}

public static class DownloadFileName
{
    private static readonly char[] Invalid = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    public static string Sanitize(string name)
    {
        var clean = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ||
                (rune.IsAscii && Array.IndexOf(Invalid, (char)rune.Value) >= 0))
                clean.Append('_');
            else
                clean.Append(rune.ToString());
        }
        var candidate = clean.ToString().Trim().TrimEnd('.', ' ');
        if (candidate.Length == 0 || candidate is "." or "..") return "download";
        var stem = candidate.Split('.')[0].TrimEnd();
        if (IsDeviceName(stem)) candidate = "_" + candidate;
        if (candidate.Length <= 160) return candidate;
        var extension = Path.GetExtension(candidate);
        if (extension.Length > 16) extension = "";
        var limit = 160 - extension.Length;
        if (char.IsHighSurrogate(candidate[limit - 1])) limit--;
        return candidate[..limit].TrimEnd('.', ' ') + extension;
    }

    private static bool IsDeviceName(string stem)
    {
        var value = stem.ToUpperInvariant();
        return value is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$" ||
            value.Length == 4 && (value.StartsWith("COM", StringComparison.Ordinal) || value.StartsWith("LPT", StringComparison.Ordinal)) &&
            "123456789¹²³".Contains(value[3]);
    }
}
