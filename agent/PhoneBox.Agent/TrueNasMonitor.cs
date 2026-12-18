using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// What a TrueNAS widget gets for one server: its name, the connection's state (and only the kind of an error), and what
/// the server last said. Never the address, the user name, the key or the system serial.
/// </summary>
public sealed record TrueNasServerStatus(string Name, string State, string? ErrorKind, long? Updated,
    TrueNasInfo? Info, IReadOnlyList<TrueNasPool>? Pools, TrueNasPool? Boot, TrueNasLive? Live);

/// <summary>
/// The server from <c>system.info</c>: its name, version and uptime (as of <paramref name="UptimeAt"/>, unix ms, so the
/// phone counts on), the CPU model, the thread count and the load averages. The serial number and the license are left out.
/// </summary>
public sealed record TrueNasInfo(string? Hostname, string? Version, double? UptimeSec, long UptimeAt, string? Model, int? Cores, double[]? Load);

/// <summary>
/// One pool: its health, the space used out of the usable space (from its root dataset, as the TrueNAS web interface shows
/// it; the raw vdev size when the dataset is not readable), the data vdevs' layout, the error count and the last scan.
/// </summary>
public sealed record TrueNasPool(string Name, string? Status, bool? Healthy, bool? Warning, long? Used, long? Size,
    string? Layout, int? Vdevs, int? Disks, long? Errors, TrueNasScan? Scan);

/// <summary>The pool's last or running scrub or resilver; <paramref name="End"/> in unix ms, <paramref name="Percent"/> while it runs.</summary>
public sealed record TrueNasScan(string? Function, string? State, long? End, double? Percent, long? Errors);

/// <summary>The live figures from <c>reporting.realtime</c>: CPU use and temperature, memory and network rates in bytes per second.</summary>
public sealed record TrueNasLive(double? Cpu, double? CpuTemp, long? MemTotal, long? MemAvailable, long? Arc, long? Rx, long? Tx, long At);

/// <summary>The answer to Settings › TrueNAS › Test: whether the server took the key, its certificate's fingerprint, its name and version.</summary>
public sealed record TrueNasTestResult(bool Ok, string? ErrorKind, string? Fingerprint, string? Hostname, string? Version);

/// <summary>A failure with only its kind, for the phone and the settings page: an exception's text could name the address.</summary>
internal sealed class TrueNasFailure(string kind) : Exception(kind)
{
    public string Kind { get; } = kind;
}

/// <summary>
/// Turns the TrueNAS API's answers into what the widget shows. Pure, so the tests feed it saved answers. Every field is
/// optional: a value of the wrong type is left out, never guessed.
/// </summary>
internal static class TrueNasReport
{
    internal static TrueNasInfo? Info(JsonElement e, long now)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        double[]? load = e.TryGetProperty("loadavg", out var l) && l.ValueKind == JsonValueKind.Array
            ? l.EnumerateArray().Select(Num).Where(d => d is not null).Select(d => Math.Round(d!.Value, 2)).Take(3).ToArray()
            : null;
        return new TrueNasInfo(Text(e, "hostname", 64), Text(e, "version", 64), Num(e, "uptime_seconds") is { } up && up >= 0 ? Math.Round(up) : null,
            now, Text(e, "model", 80), Num(e, "cores") is { } c && c is > 0 and < 4096 ? (int)c : null, load is { Length: > 0 } ? load : null);
    }

    /// <summary>The pools from <c>pool.query</c>, with each one's used and available space from its root dataset when given.</summary>
    internal static List<TrueNasPool> Pools(JsonElement pools, JsonElement? datasets)
    {
        var space = new Dictionary<string, (long? Used, long? Available)>(StringComparer.Ordinal);
        if (datasets is { ValueKind: JsonValueKind.Array } ds)
            foreach (var d in ds.EnumerateArray())
                if (Text(d, "name", 256) is { } name && !name.Contains('/'))
                    space[name] = (Parsed(d, "used"), Parsed(d, "available"));
        var list = new List<TrueNasPool>();
        if (pools.ValueKind != JsonValueKind.Array) return list;
        foreach (var p in pools.EnumerateArray())
            if (Pool(p, space) is { } pool) list.Add(pool);
        return list;
    }

    internal static TrueNasPool? Pool(JsonElement p, IReadOnlyDictionary<string, (long? Used, long? Available)>? space = null)
    {
        if (p.ValueKind != JsonValueKind.Object || Text(p, "name", 128) is not { } name) return null;
        long? used = null, size = null;
        if (space is not null && space.TryGetValue(name, out var s) && s.Used is { } u && s.Available is { } a) (used, size) = (u, u + a);
        else (used, size) = (Long(p, "allocated"), Long(p, "size"));
        string? layout = null;
        int? vdevs = null, disks = null;
        long errors = 0;
        var anyErrors = false;
        if (p.TryGetProperty("topology", out var top) && top.ValueKind == JsonValueKind.Object)
        {
            foreach (var group in top.EnumerateObject())
            {
                if (group.Value.ValueKind != JsonValueKind.Array) continue;
                foreach (var v in group.Value.EnumerateArray())
                {
                    if (v.ValueKind != JsonValueKind.Object) continue;
                    CountErrors(v, 0, ref errors, ref anyErrors);
                    if (group.Name != "data") continue;
                    vdevs = (vdevs ?? 0) + 1;
                    var children = v.TryGetProperty("children", out var ch) && ch.ValueKind == JsonValueKind.Array ? ch.GetArrayLength() : 0;
                    disks = (disks ?? 0) + Math.Max(1, children);
                    layout ??= Text(v, "type", 16);
                }
            }
        }
        return new TrueNasPool(name, Text(p, "status", 16), Bool(p, "healthy"), Bool(p, "warning"), used, size, layout, vdevs, disks,
            anyErrors ? errors : null, Scan(p));
    }

    /// <summary>
    /// A vdev's read, write and checksum errors and its disks' (ZFS counts them where they happen, as <c>zpool status</c>
    /// shows them), down to a few levels.
    /// </summary>
    private static void CountErrors(JsonElement v, int depth, ref long errors, ref bool any)
    {
        if (v.ValueKind != JsonValueKind.Object || depth > 3) return;
        if (v.TryGetProperty("stats", out var st) && st.ValueKind == JsonValueKind.Object)
            foreach (var k in (ReadOnlySpan<string>)["read_errors", "write_errors", "checksum_errors"])
                if (Long(st, k) is { } n) { errors += n; any = true; }
        if (v.TryGetProperty("children", out var ch) && ch.ValueKind == JsonValueKind.Array)
            foreach (var c in ch.EnumerateArray()) CountErrors(c, depth + 1, ref errors, ref any);
    }

    private static TrueNasScan? Scan(JsonElement p)
    {
        if (!p.TryGetProperty("scan", out var s) || s.ValueKind != JsonValueKind.Object) return null;
        var state = Text(s, "state", 16);
        if (state is null) return null;
        return new TrueNasScan(Text(s, "function", 16), state, Date(s, "end_time"),
            state == "SCANNING" && Num(s, "percentage") is { } pc ? Math.Round(Math.Clamp(pc, 0, 100), 1) : null, Long(s, "errors"));
    }

    /// <summary>One <c>reporting.realtime</c> event's fields; the network is the sum of the interfaces whose link is up.</summary>
    internal static TrueNasLive? Live(JsonElement f, long now)
    {
        if (f.ValueKind != JsonValueKind.Object) return null;
        double? cpu = null, temp = null;
        if (f.TryGetProperty("cpu", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("cpu", out var all) && all.ValueKind == JsonValueKind.Object)
        {
            cpu = Num(all, "usage") is { } u ? Math.Round(Math.Clamp(u, 0, 100), 1) : null;
            temp = Num(all, "temp") is { } t && t is > -50 and < 200 ? Math.Round(t, 1) : null;
        }
        long? total = null, available = null, arc = null;
        if (f.TryGetProperty("memory", out var m) && m.ValueKind == JsonValueKind.Object)
        {
            total = Long(m, "physical_memory_total");
            available = Long(m, "physical_memory_available");
            arc = Long(m, "arc_size");
        }
        long? rx = null, tx = null;
        if (f.TryGetProperty("interfaces", out var ifs) && ifs.ValueKind == JsonValueKind.Object)
            foreach (var i in ifs.EnumerateObject())
            {
                if (i.Value.ValueKind != JsonValueKind.Object || Text(i.Value, "link_state", 32) is { } link && link != "LINK_STATE_UP") continue;
                if (Long(i.Value, "received_bytes_rate") is { } r) rx = (rx ?? 0) + r;
                if (Long(i.Value, "sent_bytes_rate") is { } s) tx = (tx ?? 0) + s;
            }
        return new TrueNasLive(cpu, temp, total, available, arc, rx, tx, now);
    }

    private static long? Parsed(JsonElement d, string name) =>
        d.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? Long(v, "parsed") : null;

    /// <summary>A date as the middleware sends it, <c>{"$date": ms}</c>.</summary>
    private static long? Date(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? Long(v, "$date") : null;

    internal static string? Text(JsonElement o, string name, int max)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return null;
        var s = new string((v.GetString() ?? "").Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        return s.Length == 0 ? null : s.Length > max ? s[..max] : s;
    }

    private static bool? Bool(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;

    private static double? Num(JsonElement o, string name) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) ? Num(v) : null;
    private static double? Num(JsonElement v) =>
        v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) && Math.Abs(d) < 1e18 ? d : null;
    private static long? Long(JsonElement o, string name) => Num(o, name) is { } d && d >= 0 ? (long)d : null;
}

/// <summary>
/// One JSON-RPC 2.0 connection to a TrueNAS server's <c>/api/current</c>: requests are matched to answers by id, and
/// events (<c>collection_update</c>) go to <see cref="OnEvent"/>. The TLS handshake accepts only the pinned certificate,
/// and the connection goes only to a local address, so the key never leaves for anywhere else.
/// </summary>
internal sealed class TrueNasRpc : IAsyncDisposable
{
    /// <summary>The largest message read: a pool list with many disks stays far below it.</summary>
    internal const int MaxMessageBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(20);

    /// <summary>What the TLS handshake saw: the certificate's fingerprint, and whether it was refused for not being the pinned one.</summary>
    internal sealed class Trust
    {
        public volatile string? Seen;
        public volatile bool Rejected;
    }

    private readonly ClientWebSocket _ws;
    private readonly HttpMessageInvoker _invoker;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly Task _reading;
    private long _id;

    /// <summary>Called with each event's parameters (collection, fields), on the reading task.</summary>
    public Action<JsonElement>? OnEvent { get; set; }

    /// <summary>Completes when the connection is lost or closed.</summary>
    public Task Closed => _reading;

    private TrueNasRpc(ClientWebSocket ws, HttpMessageInvoker invoker)
    {
        _ws = ws;
        _invoker = invoker;
        _reading = Task.Run(ReadLoopAsync);
    }

    /// <summary>
    /// Opens the WebSocket to <c>wss://host:port/api/current</c>. Throws <see cref="TrueNasFailure"/> with a kind; the
    /// handshake refuses any certificate but the pinned one before anything is sent.
    /// </summary>
    internal static async Task<TrueNasRpc> ConnectAsync(TrueNasServer s, Func<string, CancellationToken, Task<IPAddress[]>> resolve, Trust trust, CancellationToken ct)
    {
        if (s.Fingerprint is not { } pin) throw new TrueNasFailure("config");
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            ConnectCallback = async (ctx, token) =>
            {
                // a name that resolves to no local address is refused before anything is sent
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
                // the pin is the only check: a NAS's own certificate names neither its address nor a known authority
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
        var invoker = new HttpMessageInvoker(handler);
        var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        ws.Options.SetRequestHeader("User-Agent", "PhoneBox/" + AppPaths.Version);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var host = s.Host!.Contains(':') ? $"[{s.Host}]" : s.Host;
        try
        {
            await ws.ConnectAsync(new Uri($"wss://{host}:{s.Port}/api/current"), invoker, timeout.Token);
        }
        catch (Exception e)
        {
            ws.Dispose();
            invoker.Dispose();
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            throw new TrueNasFailure(KindOf(e, trust, pin));
        }
        return new TrueNasRpc(ws, invoker);
    }

    /// <summary>The kind of a failed connection; never its text, which names the address.</summary>
    internal static string KindOf(Exception e, Trust trust, string? pin)
    {
        if (trust.Rejected && trust.Seen is { } seen && seen != pin) return "pinChanged";
        if (Find<TrueNasFailure>(e) is { } f) return f.Kind;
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
        // the server answered the upgrade with a plain HTTP status: no TrueNAS API at this address and port
        if (Find<WebSocketException>(e) is { WebSocketErrorCode: WebSocketError.NotAWebSocket }) return "notTrueNas";
        if (Find<HttpRequestException>(e) is { StatusCode: not null }) return "notTrueNas";
        if (e is OperationCanceledException or TimeoutException || Find<TimeoutException>(e) is not null) return "timeout";
        return "other";
    }

    private static T? Find<T>(Exception? e) where T : Exception
    {
        for (; e is not null; e = e.InnerException) if (e is T t) return t;
        return null;
    }

    /// <summary>
    /// Logs in with the API key (<c>auth.login_ex</c>, API_KEY_PLAIN, without the user's details in the answer). A refused
    /// key is "auth", an expired one "expired".
    /// </summary>
    internal async Task LoginAsync(string username, string apiKey, CancellationToken ct)
    {
        var r = await CallAsync("auth.login_ex", [new Dictionary<string, object>
        {
            ["mechanism"] = "API_KEY_PLAIN", ["username"] = username, ["api_key"] = apiKey,
            ["login_options"] = new Dictionary<string, object> { ["user_info"] = false },
        }], ct);
        var type = r.ValueKind == JsonValueKind.Object ? TrueNasReport.Text(r, "response_type", 32) : null;
        if (type == "SUCCESS") return;
        throw new TrueNasFailure(type == "EXPIRED" ? "expired" : "auth");
    }

    /// <summary>Calls a method and answers its result, cloned. A JSON-RPC error becomes a <see cref="TrueNasFailure"/>.</summary>
    internal async Task<JsonElement> CallAsync(string method, object[] args, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _id);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, method, @params = args });
            await _send.WaitAsync(ct);
            try { await _ws.SendAsync(body, WebSocketMessageType.Text, true, ct); }
            finally { _send.Release(); }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(CallTimeout);
            try { return await tcs.Task.WaitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TrueNasFailure("timeout"); }
        }
        catch (WebSocketException) { throw new TrueNasFailure("other"); }
        finally { _pending.TryRemove(id, out _); }
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[64 * 1024];
        var message = new MemoryStream();
        try
        {
            while (_ws.State == WebSocketState.Open && !_stop.IsCancellationRequested)
            {
                var r = await _ws.ReceiveAsync(buffer, _stop.Token);
                if (r.MessageType == WebSocketMessageType.Close) break;
                if (message.Length + r.Count > MaxMessageBytes) break; // not an answer worth reading: drop the connection
                message.Write(buffer, 0, r.Count);
                if (!r.EndOfMessage) continue;
                Dispatch(message.GetBuffer().AsSpan(0, (int)message.Length));
                // a big answer (a pool list, up to 8 MB) is not kept for the rest of the connection
                if (message.Capacity > 1024 * 1024) { message.Dispose(); message = new MemoryStream(); }
                else message.SetLength(0);
            }
        }
        catch (Exception) { /* the connection was lost or closed */ }
        finally
        {
            message.Dispose();
            foreach (var (_, tcs) in _pending) tcs.TrySetException(new TrueNasFailure("other"));
        }
    }

    private void Dispatch(ReadOnlySpan<byte> json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json.ToArray()); }
        catch (JsonException) { return; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt64(out var id))
            {
                if (!_pending.TryGetValue(id, out var tcs)) return;
                if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object) tcs.TrySetException(new TrueNasFailure(ErrorKind(err)));
                else if (root.TryGetProperty("result", out var result)) tcs.TrySetResult(result.Clone());
                else tcs.TrySetException(new TrueNasFailure("notTrueNas"));
                return;
            }
            if (root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String && m.GetString() == "collection_update"
                && root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object)
            {
                try { OnEvent?.Invoke(p); } catch (Exception) { /* a bad event changes nothing */ }
            }
        }
    }

    /// <summary>
    /// The kind of a JSON-RPC error: a method the key's role may not call (EACCES) is "role", a session that is not logged in
    /// "auth", a method this version does not have "version"; anything else "other".
    /// </summary>
    internal static string ErrorKind(JsonElement err)
    {
        var code = err.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var n) ? n : 0;
        if (code == -32601) return "version";
        var errno = err.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object && d.TryGetProperty("error", out var e)
            && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var x) ? x : 0;
        return errno switch { 13 => "role", 207 => "auth", _ => "other" };
    }

    public async ValueTask DisposeAsync()
    {
        // say goodbye first: cancelling a pending receive aborts the WebSocket, and an aborted one sends no close frame
        if (_ws.State == WebSocketState.Open)
        {
            using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closing.Token); } catch (Exception) { }
        }
        _stop.Cancel();
        try { await _reading.WaitAsync(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        _ws.Dispose();
        _invoker.Dispose();
        _stop.Dispose();
        _send.Dispose();
    }
}

/// <summary>
/// The connections to the TrueNAS servers in the settings, each one only while a TrueNAS widget on an enabled page shows
/// it. Each logs in with the server's read-only key, reads <c>system.info</c>, the pools (with their root datasets' space)
/// and the boot pool every minute, and subscribes to <c>reporting.realtime</c> only while an overview shows the server. It
/// calls nothing that changes the server, and never a method that reads a disk (<c>disk.temperatures</c> would wake a
/// sleeping drive). A failure is retried with a longer wait each time, and only the kind of an error is kept.
/// </summary>
public sealed class TrueNasMonitor(ConfigStore config, ILogger<TrueNasMonitor> log) : BackgroundService
{
    public const string WidgetType = "truenas";
    internal const string Off = "off", Connecting = "connecting", Connected = "connected", Error = "error";
    private static readonly SemaphoreSlim TestGate = new(1, 1);

    private sealed class Link
    {
        /// <summary>The server's address, port, user, key and pin this link uses; <see cref="LiveFeed"/> whether it subscribes to the live feed.</summary>
        public required string Signature;
        public required bool LiveFeed;
        public required CancellationTokenSource Stop;
        private readonly object _gate = new();
        private bool _ended;
        public void Cancel() { lock (_gate) if (!_ended) Stop.Cancel(); }
        public void End() { lock (_gate) { _ended = true; Stop.Dispose(); } }
        public volatile string State = Connecting;
        public volatile string? ErrorKind;
        public long Updated;
        public volatile TrueNasInfo? Info;
        public volatile IReadOnlyList<TrueNasPool>? Pools;
        public volatile TrueNasPool? Boot;
        public volatile TrueNasLive? Live;
    }

    private readonly ConcurrentDictionary<string, Link> _links = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For tests: how often a shown server is read, the first wait after a failure, and how names resolve.</summary>
    internal TimeSpan PollEvery { get; init; } = TimeSpan.FromSeconds(60);
    internal TimeSpan FirstRetry { get; init; } = TimeSpan.FromSeconds(10);
    internal TimeSpan MaxRetry { get; init; } = TimeSpan.FromMinutes(5);
    internal TimeSpan ConfigCheck { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>A live figure older than this is left out: the subscription stopped sending.</summary>
    internal TimeSpan LiveStale { get; init; } = TimeSpan.FromSeconds(30);
    internal Func<string, CancellationToken, Task<IPAddress[]>> Resolve { get; init; } = Dns.GetHostAddressesAsync;

    /// <summary>The widget's answer: every server in the settings, in their order.</summary>
    public IReadOnlyList<TrueNasServerStatus> Snapshot() => Snapshot(config.Get().TrueNas);

    /// <summary>The widget's answer for <paramref name="cfg"/>, the configuration the caller also reads its switch from.</summary>
    public IReadOnlyList<TrueNasServerStatus> Snapshot(TrueNasConfig cfg)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return cfg.Servers.Select(s =>
        {
            var link = cfg.Enabled ? _links.GetValueOrDefault(s.Name!) : null;
            if (link is null) return new TrueNasServerStatus(s.Name!, Off, null, null, null, null, null, null);
            // the server's address or key changed and the old link isn't replaced yet: what it read is another server's
            if (link.Signature != Signature(s)) return new TrueNasServerStatus(s.Name!, Connecting, null, null, null, null, null, null);
            var at = Interlocked.Read(ref link.Updated);
            var live = link.Live is { } l && now - l.At <= LiveStale.TotalMilliseconds ? l : null;
            return new TrueNasServerStatus(s.Name!, link.State, link.ErrorKind, at > 0 ? at : null, link.Info, link.Pools, link.Boot, live);
        }).ToList();
    }

    /// <summary>
    /// The servers a TrueNAS widget on an enabled page (or in an enabled Smart Stack) shows, and whether an overview shows
    /// it (only then is the live feed asked for). A widget with no server name shows the first server. With no such widget,
    /// no server is connected.
    /// </summary>
    internal static Dictionary<string, (TrueNasServer Server, bool Live)> Shown(AgentConfig c)
    {
        var shown = new Dictionary<string, (TrueNasServer, bool)>(StringComparer.OrdinalIgnoreCase);
        var servers = c.TrueNas.Servers;
        if (servers.Count == 0) return shown;
        foreach (var w in c.Widgets(enabledPagesOnly: true).Where(w => w.Type == WidgetType))
        {
            var want = (w.Str("server") ?? "").Trim();
            var s = want.Length == 0 ? servers[0] : servers.FirstOrDefault(x => string.Equals(x.Name, want, StringComparison.OrdinalIgnoreCase));
            if (s is null) continue;
            var live = w.Str("show") != "pools"; // as the phone draws it: anything but "pools" is the overview
            shown[s.Name!] = (s, live || (shown.TryGetValue(s.Name!, out var before) && before.Item2));
        }
        return shown;
    }

    private static string Signature(TrueNasServer s) => $"{s.Host}|{s.Port}|{s.Username}|{s.ApiKey}|{s.Fingerprint}";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var all = config.Get();
                var wanted = all.TrueNas.Enabled ? Shown(all) : [];
                foreach (var (key, link) in _links)
                    // a changed server, or an overview added or taken away (the live feed is asked for when connecting)
                    if (!wanted.TryGetValue(key, out var w) || Signature(w.Server) != link.Signature || w.Live != link.LiveFeed)
                    {
                        link.Cancel();
                        _links.TryRemove(key, out _);
                    }
                foreach (var (key, (server, live)) in wanted)
                {
                    if (_links.ContainsKey(key)) continue;
                    var link = new Link { Signature = Signature(server), LiveFeed = live, Stop = CancellationTokenSource.CreateLinkedTokenSource(ct) };
                    _links[key] = link;
                    var token = link.Stop.Token;
                    _ = Task.Run(async () =>
                    {
                        try { await RunAsync(server, live, link, token); }
                        finally { link.End(); }
                    }, CancellationToken.None);
                }
                await Task.Delay(ConfigCheck, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            foreach (var link in _links.Values) link.Cancel();
            _links.Clear();
        }
    }

    /// <summary>One server: connect, log in, read every minute until the connection drops; wait longer each time it fails.</summary>
    private async Task RunAsync(TrueNasServer s, bool live, Link link, CancellationToken ct)
    {
        var wait = FirstRetry;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // never without a pin, a user and a key: the key goes only to the pinned certificate
                if (s.Fingerprint is null || s.Username is null || s.ApiKey is null) throw new TrueNasFailure("config");
                link.State = Connecting;
                var trust = new TrueNasRpc.Trust();
                await using var rpc = await TrueNasRpc.ConnectAsync(s, Resolve, trust, ct);
                await rpc.LoginAsync(s.Username, s.ApiKey, ct);
                if (live)
                {
                    rpc.OnEvent = p =>
                    {
                        if (TrueNasReport.Text(p, "collection", 64) == "reporting.realtime" && p.TryGetProperty("fields", out var f))
                            link.Live = TrueNasReport.Live(f, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    };
                    // a key whose role may not read the live figures still shows the rest
                    try { await rpc.CallAsync("core.subscribe", ["reporting.realtime"], ct); }
                    catch (TrueNasFailure f) when (Optional(f)) { rpc.OnEvent = null; }
                }
                var reported = link.ErrorKind is not null;
                while (!ct.IsCancellationRequested)
                {
                    await ReadAsync(rpc, link, ct);
                    if (reported) { log.LogInformation("TrueNAS server {Name}: connected", s.Name); reported = false; }
                    link.ErrorKind = null;
                    link.State = Connected;
                    wait = FirstRetry;
                    var next = Task.Delay(PollEvery, ct);
                    if (await Task.WhenAny(next, rpc.Closed) == rpc.Closed) throw new TrueNasFailure("other");
                    await next;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                var kind = e is TrueNasFailure f ? f.Kind : "other";
                if (link.ErrorKind != kind) log.LogInformation("TrueNAS server {Name}: {Kind}", s.Name, kind); // never the address
                link.ErrorKind = kind;
                link.State = Error;
                link.Live = null;
                // a refused or expired key, a missing role or a changed certificate will not fix itself soon: wait long,
                // from the first failure on; anything else waits longer each time
                var lasting = kind is "auth" or "expired" or "role" or "pinChanged" or "config";
                try { await Task.Delay(lasting ? MaxRetry : wait, ct); } catch (OperationCanceledException) { return; }
                if (!lasting) wait = TimeSpan.FromMilliseconds(Math.Min(MaxRetry.TotalMilliseconds, wait.TotalMilliseconds * 2));
            }
        }
    }

    /// <summary>
    /// An optional read that may be left out: one the key's role may not make or this version does not have. A lost
    /// connection or a timeout is not: it fails the round, which is then retried.
    /// </summary>
    private static bool Optional(TrueNasFailure f) => f.Kind is "role" or "version";

    /// <summary>One round of reads: the system, the pools with their root datasets' space, and the boot pool.</summary>
    private static async Task ReadAsync(TrueNasRpc rpc, Link link, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var info = await rpc.CallAsync("system.info", [], ct);
        var pools = await rpc.CallAsync("pool.query", [], ct);
        var names = pools.ValueKind == JsonValueKind.Array
            ? pools.EnumerateArray().Select(p => TrueNasReport.Text(p, "name", 128)).OfType<string>().ToArray()
            : [];
        JsonElement? datasets = null;
        if (names.Length > 0)
        {
            // only the pools' root datasets and only their space: no children, no other property
            try
            {
                datasets = await rpc.CallAsync("pool.dataset.query", [
                    new object[] { new object[] { "name", "in", names } },
                    new Dictionary<string, object> { ["extra"] = new Dictionary<string, object> { ["retrieve_children"] = false, ["properties"] = new[] { "used", "available" } } },
                ], ct);
            }
            catch (TrueNasFailure f) when (Optional(f)) { /* the vdevs' raw size then stands in */ }
        }
        TrueNasPool? boot = null;
        try { boot = TrueNasReport.Pool(await rpc.CallAsync("boot.get_state", [], ct)); }
        catch (TrueNasFailure f) when (Optional(f)) { /* a key whose role may not read it sees no boot pool; the rest still shows */ }
        link.Info = TrueNasReport.Info(info, now);
        link.Pools = TrueNasReport.Pools(pools, datasets);
        link.Boot = boot;
        Interlocked.Exchange(ref link.Updated, now);
    }

    /// <summary>
    /// Settings › Test with what the page sent: the saved key stands in for one left out (only with the saved pin). A server
    /// the settings would drop is answered without a connection: notLocal for an address off the local network, config for
    /// anything else.
    /// </summary>
    internal static Task<TrueNasTestResult> TestTypedAsync(TrueNasServer sent, TrueNasConfig stored, CancellationToken ct,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null) =>
        TrueNasConfig.ForTest(sent, stored) is { } s
            ? TestAsync(s, ct, resolve)
            : Task.FromResult(new TrueNasTestResult(false, TrueNasConfig.IsPublicLiteral(sent.Host) ? "notLocal" : "config", null, null, null));

    /// <summary>
    /// Settings › Test. A server with no pin yet: only the TLS handshake, to read the certificate for the page to show and
    /// pin; the key goes on the next Test, to that certificate only. With a pin: another certificate is refused before
    /// anything is sent ("pinChanged", with its fingerprint, which the page pins only when the user says so); else the key
    /// logs in and <c>system.info</c> answers the server's name and version.
    /// </summary>
    internal static async Task<TrueNasTestResult> TestAsync(TrueNasServer? s, CancellationToken ct, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        if (s is null) return new(false, "config", null, null, null);
        resolve ??= Dns.GetHostAddressesAsync;
        await TestGate.WaitAsync(ct);
        try
        {
            if (s.Fingerprint is null)
            {
                try
                {
                    // each local address in turn, as the pinned connection does; the handshake only, nothing is sent
                    var local = await KlipperMonitor.LocalAddressesAsync(s.Host!, resolve, ct);
                    for (var i = 0; ; i++)
                    {
                        try { return new(false, "unpinned", await BambuMonitor.ReadCertificateAsync(local[i].ToString(), s.Port, ct), null, null); }
                        catch (MqttFailure) when (i < local.Count - 1) { }
                    }
                }
                catch (KlipperMonitor.NotLocalException) { return new(false, "notLocal", null, null, null); }
                catch (SocketException) { return new(false, "dns", null, null, null); }
                catch (MqttFailure f) { return new(false, f.Kind, null, null, null); }
            }
            // no key to send (none typed, or a saved one that had no pin): the page asks for it, TrueNAS refused nothing
            if (s.Username is null || s.ApiKey is null) return new(false, "config", null, null, null);
            var trust = new TrueNasRpc.Trust();
            try
            {
                await using var rpc = await TrueNasRpc.ConnectAsync(s, resolve, trust, ct);
                await rpc.LoginAsync(s.Username, s.ApiKey, ct);
                // logged in, but no system report: not the API this widget reads
                if (TrueNasReport.Info(await rpc.CallAsync("system.info", [], ct), 0) is not { } info) return new(false, "notTrueNas", null, null, null);
                return new(true, null, trust.Seen, info.Hostname, info.Version);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (TrueNasFailure f) { return new(false, f.Kind, f.Kind == "pinChanged" ? trust.Seen : null, null, null); }
            catch (Exception e) { return new(false, TrueNasRpc.KindOf(e, trust, s.Fingerprint), null, null, null); }
        }
        finally { TestGate.Release(); }
    }
}
