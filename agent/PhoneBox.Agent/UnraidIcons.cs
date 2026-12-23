using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace PhoneBox.Agent;

/// <summary>
/// The pictures of an Unraid server's containers. Unraid gives each one's web address, from its template; the agent
/// downloads it, so the phone never contacts that site nor sees the address, and keeps it in memory only. Public
/// addresses only, at each redirect and at the connection itself: a template comes from anyone.
/// </summary>
internal sealed class UnraidIcons(HttpMessageHandler? handler = null) : IDisposable
{
    internal const int MaxBytes = 2 * 1024 * 1024;
    private const int MaxKept = 256, MaxRedirects = 5;
    private const long MaxKeptBytes = 32L * 1024 * 1024;
    /// <summary>How long a picture that could not be read is not asked for again.</summary>
    internal TimeSpan RetryAfter { get; init; } = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(6);

    private readonly HttpClient _http = NewClient(handler);
    private readonly SemaphoreSlim _gate = new(6);
    private readonly object _lock = new();
    private readonly Dictionary<string, ((byte[] Data, string Type)? Picture, long At)> _kept = new(StringComparer.Ordinal);
    private long _bytes;

    private static HttpClient NewClient(HttpMessageHandler? handler)
    {
        var http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(4),
            AutomaticDecompression = DecompressionMethods.All,
            ConnectCallback = RadioBrowserDirectory.ConnectPublicEndpointAsync,
        }) { Timeout = Timeout.InfiniteTimeSpan }; // the limit is per picture, its body included
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PhoneBox/" + AppPaths.Version);
        return http;
    }

    /// <summary>The address of a picture the agent may download, or null: http(s), to a public address.</summary>
    internal static string? Usable(string? url) =>
        url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && RadioBrowserDirectory.IsSafePublicUri(uri) ? url : null;

    /// <summary>What the phone asks for a picture by: it says nothing of the address, and changes with it.</summary>
    internal static string Id(string url) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)), 0, 8).ToLowerInvariant();

    /// <summary>The picture at an address, or null; <paramref name="wanted"/> says whether a container still has it.</summary>
    internal async Task<(byte[] Data, string Type)?> GetAsync(string url, Func<bool> wanted, CancellationToken ct)
    {
        if (Kept(url, out var ready)) return ready;
        await _gate.WaitAsync(ct);
        try
        {
            if (!wanted()) return null; // turned off or changed while it waited
            if (Kept(url, out ready)) return ready;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            (byte[] Data, string Type)? picture = null;
            try { picture = await DownloadAsync(new Uri(url), limit.Token); }
            catch (Exception) when (!ct.IsCancellationRequested) { } // the widget keeps the name's first letter
            Keep(url, picture);
            return wanted() ? picture : null;
        }
        finally { _gate.Release(); }
    }

    private bool Kept(string url, out (byte[] Data, string Type)? picture)
    {
        lock (_lock)
        {
            var found = _kept.TryGetValue(url, out var k) && (k.Picture is not null || Environment.TickCount64 - k.At < RetryAfter.TotalMilliseconds);
            picture = found ? k.Picture : null;
            return found;
        }
    }

    private void Keep(string url, (byte[] Data, string Type)? picture)
    {
        lock (_lock)
        {
            var size = picture?.Data.Length ?? 0;
            if (_kept.Remove(url, out var old)) _bytes -= old.Picture?.Data.Length ?? 0;
            if (_kept.Count >= MaxKept || _bytes + size > MaxKeptBytes) { _kept.Clear(); _bytes = 0; }
            _kept[url] = (picture, Environment.TickCount64);
            _bytes += size;
        }
    }

    /// <summary>Forgets every picture: no server shows its containers any more.</summary>
    internal void Clear() { lock (_lock) { _kept.Clear(); _bytes = 0; } }

    private async Task<(byte[] Data, string Type)?> DownloadAsync(Uri uri, CancellationToken ct)
    {
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!RadioBrowserDirectory.IsSafePublicUri(uri)) return null;
            using var res = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location is { } location)
            {
                var next = new Uri(uri, location);
                if (uri.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps) return null;
                uri = next;
                continue;
            }
            if (!res.IsSuccessStatusCode || res.Content.Headers.ContentLength > MaxBytes) return null;
            await using var body = await res.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            for (int n; (n = await body.ReadAsync(chunk, ct)) > 0;)
            {
                if (buffer.Length + n > MaxBytes) return null;
                buffer.Write(chunk, 0, n);
            }
            var data = buffer.ToArray();
            // what it is by its first bytes, not by what the site says; an SVG, which can hold a script, is left out
            return RadioLogoCache.DetectRasterMime(data) is { } type ? (data, type) : null;
        }
        return null;
    }

    public void Dispose() => _http.Dispose();
}
