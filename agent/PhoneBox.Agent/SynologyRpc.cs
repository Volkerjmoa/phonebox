using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// A failure with only its kind, for the phone and the settings page: an exception's text could name the address.
/// </summary>
internal sealed class SynologyFailure(string kind) : Exception(kind)
{
    public string Kind { get; } = kind;
}

/// <summary>
/// The answer from Settings › TrueNAS › Test for a Synology server: whether the server took the key, its certificate's
/// fingerprint, its name and version.
/// </summary>
/// <param name="Ok">Whether the test succeeded.</param>
/// <param name="ErrorKind">The kind of error, or null on success.</param>
/// <param name="Fingerprint">The certificate's SHA-256 fingerprint, or null.</param>
/// <param name="Hostname">The server's hostname, or null.</param>
/// <param name="Version">The DSM version string, or null.</param>
public sealed record SynologyTestResult(bool Ok, string? ErrorKind, string? Fingerprint, string? Hostname, string? Version);

/// <summary>
/// One HTTP REST connection to a Synology DSM server's <c>/webapi/</c>: login with a password to get a SID, then call API
/// methods with it. The TLS handshake accepts only the pinned certificate, and the connection goes only to a local address,
/// so the password never leaves for anywhere else.
/// </summary>
internal sealed class SynologyRpc : IAsyncDisposable
{
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(20);
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(6),
        MaxConnectionsPerServer = 1,
    })
    { Timeout = CallTimeout };

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _sid;
    private readonly Trust _trust;
    private readonly string _pin;
    private bool _disposed;

    private SynologyRpc(HttpClient http, string baseUrl, string sid, Trust trust, string pin)
    {
        _http = http;
        _baseUrl = baseUrl;
        _sid = sid;
        _trust = trust;
        _pin = pin;
    }

    /// <summary>
    /// What the TLS handshake saw: the certificate's fingerprint, and whether it was refused for not being the pinned one.
    /// </summary>
    internal sealed class Trust
    {
        public volatile string? Seen;
        public volatile bool Rejected;
    }

    /// <summary>
    /// Logs in to the Synology DSM API. Throws <see cref="SynologyFailure"/> with a kind; the handshake refuses any
    /// certificate but the pinned one before anything is sent.
    /// </summary>
    internal static async Task<SynologyRpc> ConnectAsync(TrueNasServer s, Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Trust trust, CancellationToken ct)
    {
        if (s.Fingerprint is not { } pin) throw new SynologyFailure("config");
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            ConnectCallback = async (ctx, token) =>
            {
                var local = await KlipperMonitor.LocalAddressesAsync(ctx.DnsEndPoint.Host, resolve, token);
                for (var i = 0; ; i++)
                {
                    var socket = new Socket(local[i].AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(local[i], ctx.DnsEndPoint.Port), token);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (SocketException) when (i < local.Count - 1) { socket.Dispose(); }
                    catch { socket.Dispose(); throw; }
                }
            },
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    if (certificate is null) return false;
                    var seen = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())).ToLowerInvariant();
                    trust.Seen = seen;
                    var ok = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(seen), Encoding.ASCII.GetBytes(pin));
                    if (!ok) trust.Rejected = true;
                    return ok;
                },
            },
        };
        var http = new HttpClient(handler) { Timeout = CallTimeout, MaxResponseContentBufferSize = KlipperMonitor.MaxBodyBytes };
        var host = s.Host!.Contains(':') ? $"[{s.Host}]" : s.Host;
        var baseUrl = $"https://{host}:{s.Port}";

        try
        {
            // Step 1: login to get SID
            var loginUrl = $"{baseUrl}/webapi/auth.cgi?api=SYNO.API.Auth&version=6&method=login&account={Uri.EscapeDataString(s.Username ?? "")}&passwd={Uri.EscapeDataString(s.ApiKey ?? "")}&format=sid&session=FileStation";
            using var loginCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            loginCts.CancelAfter(TimeSpan.FromSeconds(10));
            var loginResp = await http.GetAsync(loginUrl, loginCts.Token);
            var loginBody = await loginResp.Content.ReadAsStringAsync(ct);
            using var loginDoc = JsonDocument.Parse(loginBody);
            var loginRoot = loginDoc.RootElement;

            if (!loginRoot.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True || !success.GetBoolean())
            {
                var errCode = loginRoot.TryGetProperty("error", out var err) && err.TryGetProperty("code", out var code) ? code.GetInt32() : 0;
                http.Dispose();
                throw errCode switch
                {
                    400 => new SynologyFailure("auth"),      // invalid credentials
                    401 => new SynologyFailure("auth"),      // guest or disabled account
                    402 => new SynologyFailure("expired"),   // permission denied
                    403 => new SynologyFailure("expired"),   // OTP required
                    408 => new SynologyFailure("auth"),      // timeout
                    409 => new SynologyFailure("auth"),      // 2-factor required
                    _ => new SynologyFailure("auth"),
                };
            }

            var sid = loginRoot.GetProperty("data").GetProperty("sid").GetString()!;
            return new SynologyRpc(http, baseUrl, sid, trust, pin);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            http.Dispose();
            throw new SynologyFailure("timeout");
        }
        catch (SynologyFailure) { http.Dispose(); throw; }
        catch (HttpRequestException e) when (e.StatusCode is not null)
        {
            http.Dispose();
            throw new SynologyFailure("notTrueNas");
        }
        catch (Exception e)
        {
            http.Dispose();
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            throw new SynologyFailure(KindOf(e, trust, pin));
        }
    }

    /// <summary>
    /// Calls a Synology DSM API method and returns the result element. The SID is appended to the query string.
    /// </summary>
    internal async Task<JsonElement> CallAsync(string api, int version, string method, string path, Dictionary<string, string>? extraParams, CancellationToken ct)
    {
        var query = new StringBuilder($"{_baseUrl}{path}?api={Uri.EscapeDataString(api)}&version={version}&method={Uri.EscapeDataString(method)}&_sid={Uri.EscapeDataString(_sid)}");
        if (extraParams is not null)
            foreach (var (k, v) in extraParams)
                query.Append('&').Append(Uri.EscapeDataString(k)).Append('=').Append(Uri.EscapeDataString(v));

        try
        {
            var resp = await _http.GetAsync(query.ToString(), ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (!root.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True || !success.GetBoolean())
            {
                var errCode = root.TryGetProperty("error", out var err) && err.TryGetProperty("code", out var code) ? code.GetInt32() : 0;
                throw errCode switch
                {
                    // a session gone: the next round logs in again (DSM's session codes, per its Web API guide)
                    106 or 107 or 119 => new SynologyFailure("session"),
                    105 => new SynologyFailure("role"),   // no permission for this API on the logged-in account
                    102 => new SynologyFailure("version"),   // API does not exist
                    _ => new SynologyFailure("other"),
                };
            }

            return root.GetProperty("data").Clone();
        }
        catch (SynologyFailure) { throw; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new SynologyFailure("timeout"); }
        catch (HttpRequestException)
        {
            // a handshake refused mid-session (the certificate changed) is a pin change, not just "other"
            if (_trust.Rejected && _trust.Seen is { } seen && seen != _pin) throw new SynologyFailure("pinChanged");
            throw new SynologyFailure("other");
        }
    }

    /// <summary>The kind of a failed connection; never its text, which names the address.</summary>
    internal static string KindOf(Exception e, Trust trust, string? pin)
    {
        if (trust.Rejected && trust.Seen is { } seen && seen != pin) return "pinChanged";
        if (Find<SynologyFailure>(e) is { } f) return f.Kind;
        if (Find<KlipperMonitor.NotLocalException>(e) is not null) return "notLocal";
        if (Find<AuthenticationException>(e) is not null) return "tls";
        if (Find<SocketException>(e) is { } s)
            return s.SocketErrorCode switch
            {
                SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData => "dns",
                SocketError.ConnectionRefused => "refused",
                SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable => "timeout",
                _ => "other",
            };
        if (e is OperationCanceledException or TimeoutException || Find<TimeoutException>(e) is not null) return "timeout";
        return "other";
    }

    private static T? Find<T>(Exception? e) where T : Exception
    {
        for (; e is not null; e = e.InnerException) if (e is T t) return t;
        return null;
    }

    /// <summary>Logs out and disposes the HTTP client.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            // logout: best-effort
            var logoutUrl = $"{_baseUrl}/webapi/auth.cgi?api=SYNO.API.Auth&version=6&method=logout&_sid={Uri.EscapeDataString(_sid)}";
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await _http.GetAsync(logoutUrl, cts.Token); } catch { /* best-effort */ }
        }
        finally
        {
            _http.Dispose();
        }
    }
}

/// <summary>
/// Turns the Synology DSM API's answers into what the widget shows. Pure, so the tests feed it saved answers. Every field
/// is optional: a value of the wrong type is left out, never guessed.
/// </summary>
internal static class SynologyReport
{
    /// <summary>Parse system info from SYNO.DSM.Info.</summary>
    internal static TrueNasInfo? Info(JsonElement e, long now)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var hostname = Text(e, "hostname", 64) ?? Text(e, "server_name", 64);
        var version = Text(e, "version_string", 64) ?? Text(e, "version", 64);
        var model = Text(e, "model", 80);
        return new TrueNasInfo(hostname, version, null, now, model, null, null);
    }

    /// <summary>Parse live utilization from SYNO.Core.System.Utilization.</summary>
    internal static TrueNasLive? Live(JsonElement e, long now)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        double? cpu = null;
        if (e.TryGetProperty("cpu", out var cpuEl) && cpuEl.ValueKind == JsonValueKind.Object)
        {
            if (cpuEl.TryGetProperty("system_load", out var load) && load.ValueKind == JsonValueKind.Number && load.TryGetDouble(out var l))
                cpu = Math.Round(Math.Clamp(l, 0, 100), 1);
            else if (cpuEl.TryGetProperty("total_load", out var total) && total.ValueKind == JsonValueKind.Number && total.TryGetDouble(out var t))
                cpu = Math.Round(Math.Clamp(t, 0, 100), 1);
        }
        double? cpuTemp = null;
        if (e.TryGetProperty("temperature", out var tempEl) && tempEl.ValueKind == JsonValueKind.Number && tempEl.TryGetDouble(out var tmp))
            cpuTemp = tmp is > -50 and < 200 ? Math.Round(tmp, 1) : null;

        long? memTotal = null, memAvailable = null;
        if (e.TryGetProperty("memory", out var memEl) && memEl.ValueKind == JsonValueKind.Object)
        {
            if (memEl.TryGetProperty("real_total", out var rt) && rt.ValueKind == JsonValueKind.Number && rt.TryGetInt64(out var rtl))
                memTotal = rtl;
            if (memEl.TryGetProperty("real_available", out var ra) && ra.ValueKind == JsonValueKind.Number && ra.TryGetInt64(out var ral))
                memAvailable = ral;
        }

        long? rx = null, tx = null;
        if (e.TryGetProperty("network", out var netEl) && netEl.ValueKind == JsonValueKind.Object)
        {
            if (netEl.TryGetProperty("rx", out var rxEl) && rxEl.ValueKind == JsonValueKind.Number && rxEl.TryGetInt64(out var rxl))
                rx = rxl;
            if (netEl.TryGetProperty("tx", out var txEl) && txEl.ValueKind == JsonValueKind.Number && txEl.TryGetInt64(out var txl))
                tx = txl;
        }

        return new TrueNasLive(cpu, cpuTemp, memTotal, memAvailable, null, rx, tx, now);
    }

    /// <summary>Parse storage pools from SYNO.Storage.CGI.Storage.</summary>
    internal static List<TrueNasPool> Pools(JsonElement e)
    {
        var list = new List<TrueNasPool>();
        if (e.ValueKind != JsonValueKind.Object) return list;

        // Try volumes first
        if (e.TryGetProperty("volumes", out var volumes) && volumes.ValueKind == JsonValueKind.Array)
        {
            foreach (var vol in volumes.EnumerateArray())
            {
                if (vol.ValueKind != JsonValueKind.Object) continue;
                var name = Text(vol, "vol_name", 128) ?? Text(vol, "volume_name", 128);
                if (name is null) continue;
                // DSM's statuses mapped to what the widget knows: the widget reads any status but
                // "ONLINE" as trouble, so a healthy volume reports "ONLINE" and a degraded or repairing
                // one "DEGRADED". No status in the answer: health stays unknown (null), never a
                // healthy-looking guess; a status of another word is kept as DSM said it
                var status = Text(vol, "status", 16);
                var healthy = status == "normal" || status == "healthy" ? (bool?)true
                    : status == "degraded" ? (bool?)false
                    : null;
                var warning = status == "degraded" || status == "repairing" ? (bool?)true : null;
                var widgetStatus = status is null ? null : healthy is true ? "ONLINE" : healthy is false ? "DEGRADED" : status;
                var used = Long(vol, "used");
                var size = Long(vol, "size") ?? Long(vol, "total");
                var layout = Text(vol, "raid_type", 16);
                list.Add(new TrueNasPool(name, widgetStatus, healthy, warning, used, size, layout, null, null, null, null));
            }
        }

        return list;
    }

    /// <summary>Parse disks from SYNO.Storage.CGI.Disk.</summary>
    internal static List<TrueNasDisk> Disks(JsonElement e)
    {
        var list = new List<TrueNasDisk>();
        if (e.ValueKind != JsonValueKind.Object) return list;

        if (e.TryGetProperty("disks", out var disks) && disks.ValueKind == JsonValueKind.Array)
        {
            foreach (var d in disks.EnumerateArray())
            {
                if (d.ValueKind != JsonValueKind.Object) continue;
                var name = Text(d, "dev_name", 32) ?? Text(d, "disk_name", 32) ?? Text(d, "name", 32);
                if (name is null) continue;
                var type = Text(d, "disk_type", 16) ?? Text(d, "type", 16);
                var model = Text(d, "model", 64);
                var size = Long(d, "size") ?? Long(d, "size_total");
                double? temp = null;
                if (d.TryGetProperty("temp", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetDouble(out var tv))
                    temp = tv is > -40 and < 150 ? Math.Round(tv, 1) : null;
                list.Add(new TrueNasDisk(name, type, model, size, null, temp, null, null));
            }
        }

        return list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(32).ToList();
    }

    internal static string? Text(JsonElement o, string name, int max)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return null;
        var s = new string((v.GetString() ?? "").Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        return s.Length == 0 ? null : s.Length > max ? s[..max] : s;
    }

    private static long? Long(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) && n >= 0 ? n : null;
}
