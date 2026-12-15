using System.Diagnostics;
using System.Text.Json;

namespace PhoneBox.Agent;

public sealed record PcAudioOutputState(bool Supported, string Target, bool Streaming, int SampleRate, int Channels);

/// <summary>
/// Routes the computer's audio output to the paired phone (for playback on a Bluetooth speaker or headphones connected
/// to the phone) using a self-cleaning PipeWire virtual sink on Linux (<c>pw-cat</c> with <c>media.class=Audio/Sink</c>).
/// When the phone disconnects, switches back to computer speakers, or the agent stops, the virtual sink exits and
/// PipeWire / WirePlumber automatically restores the computer's original output sink.
/// </summary>
public sealed class PcAudioRouter(ILogger<PcAudioRouter> log) : IDisposable
{
    public const int SampleRate = 48_000;
    public const int Channels = 2;
    public const string SinkNodeName = "phonebox-phone-audio";
    private const int FrameBytes = Channels * 2; // 16-bit signed LE stereo PCM = 4 bytes per frame
    private const int ChunkBytes = 3840; // 20 ms of 48 kHz stereo s16le PCM
    private const int KeepaliveIntervalMs = 4_000;
    private const int ToolTimeoutMs = 3_000;

    private readonly Lock _gate = new();
    // Serializes external wpctl / pactl sink switches and restores so an ending session can never overwrite a newer session's sink.
    // Lock ordering rule: always acquire _sinkSwitchGate before _gate, never the reverse.
    private readonly SemaphoreSlim _sinkSwitchGate = new(1, 1);
    private readonly Lazy<bool> _supported = new(() =>
        OperatingSystem.IsLinux() && FindTool("pw-cat") is not null && FindTool("wpctl") is not null && FindTool("pw-dump") is not null);

    private string _target = "pc";
    private long _sessionSeq;
    private CancellationTokenSource? _activeCts;
    private Process? _activeProc;
    private int? _previousSinkId;
    private bool _streaming;
    private bool _disposed;

    public bool Supported => _supported.Value;

    /// <summary>
    /// Output routing streams the computer's audio over USB/Wi-Fi, so it requires the explicit desktop listening opt-in
    /// (<see cref="ControlDeck.ListeningAllowed"/>) and at least one enabled Now playing widget with its <c>listen</c>
    /// option enabled on an enabled page (matching <see cref="ControlDeck.MayListen"/>).
    /// </summary>
    public static bool IsAllowed(AgentConfig cfg) =>
        ControlDeck.ListeningAllowed(cfg) && cfg.Widgets(enabledPagesOnly: true)
            .Any(w => w.Type == ControlDeck.MediaWidgetType && w.Bool("listen") == true);

    public PcAudioOutputState Snapshot(bool allowed = true)
    {
        if (!allowed)
        {
            StopActive("listening opt-in disabled");
            return new PcAudioOutputState(false, "pc", false, SampleRate, Channels);
        }
        lock (_gate) return new PcAudioOutputState(Supported, _target, _streaming, SampleRate, Channels);
    }

    public PcAudioOutputState SetTarget(string? target, bool allowed = true)
    {
        var normalized = string.Equals(target, "phone", StringComparison.OrdinalIgnoreCase) ? "phone" : "pc";
        if (!Supported || !allowed)
        {
            StopActive(allowed ? "unsupported" : "listening opt-in disabled");
            return new PcAudioOutputState(false, "pc", false, SampleRate, Channels);
        }
        if (normalized == "pc")
        {
            StopActive("switched to computer");
            return Snapshot(true);
        }
        lock (_gate)
        {
            if (!_disposed) _target = "phone";
        }
        return Snapshot(true);
    }

    /// <summary>Streams raw 48 kHz 16-bit LE stereo PCM from the virtual PipeWire sink to the phone over HTTP.</summary>
    public async Task StreamAsync(HttpContext ctx, Func<bool> isAllowed, CancellationToken requestCt)
    {
        if (!Supported)
        {
            ctx.Response.StatusCode = StatusCodes.Status501NotImplemented;
            return;
        }
        if (!isAllowed())
        {
            StopActive("listening opt-in disabled");
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        CancellationTokenSource sessionCts;
        long seq;
        lock (_gate)
        {
            if (_disposed) { ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable; return; }
            _activeCts?.Cancel();
            KillProcessLocked();
            seq = ++_sessionSeq;
            sessionCts = CancellationTokenSource.CreateLinkedTokenSource(requestCt);
            _activeCts = sessionCts;
            _target = "phone";
            _streaming = true;
        }

        // Start opt-out monitoring before capture or sink discovery so revoking consent aborts setup promptly too.
        var optOutWatch = Task.Run(async () =>
        {
            try
            {
                while (!sessionCts.IsCancellationRequested)
                {
                    await Task.Delay(1000, sessionCts.Token);
                    if (!isAllowed()) { sessionCts.Cancel(); break; }
                }
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);

        Process? proc = null;
        try
        {
            var origSink = await ReadDefaultSinkIdAsync(sessionCts.Token);
            if (!isAllowed())
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            proc = StartCaptureProcess();
            if (proc is null)
            {
                ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
                return;
            }
            lock (_gate)
            {
                if (seq != _sessionSeq || _disposed) { TryKill(proc); proc = null; return; }
                _activeProc = proc;
                if (origSink is not null) _previousSinkId = origSink;
            }

            // Wait briefly for PipeWire to publish our Audio/Sink node, then make it the default output sink at 100% unity gain.
            var sinkId = await WaitForSinkNodeIdAsync(SinkNodeName, sessionCts.Token);
            if (sinkId is not { } id)
            {
                log.LogWarning("pc audio output: virtual sink {Name} did not appear in pw-dump", SinkNodeName);
                ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            var routed = false;
            var forbidden = false;
            await _sinkSwitchGate.WaitAsync(sessionCts.Token);
            try
            {
                lock (_gate)
                {
                    if (seq != _sessionSeq || _disposed) return;
                }
                if (!isAllowed())
                {
                    forbidden = true;
                }
                else if (await RunToolAsync("wpctl", sessionCts.Token, "set-default", id.ToString()) is not null)
                {
                    await RunToolAsync("wpctl", sessionCts.Token, "set-mute", id.ToString(), "0");
                    await RunToolAsync("wpctl", sessionCts.Token, "set-volume", id.ToString(), "1.0");
                    await MoveActiveSinkInputsAsync(SinkNodeName, sessionCts.Token);
                    routed = true;
                    log.LogInformation("pc audio output routed to phone (virtual sink {SinkId}, previous {Prev})", id, origSink);
                }
                else
                {
                    log.LogWarning("pc audio output: wpctl set-default failed for virtual sink {SinkId}", id);
                }
            }
            finally
            {
                _sinkSwitchGate.Release();
            }

            if (forbidden || !isAllowed())
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (!routed)
            {
                ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            ctx.Response.StatusCode = StatusCodes.Status200OK;
            ctx.Response.ContentType = "application/octet-stream";
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers["X-Audio-Rate"] = SampleRate.ToString();
            ctx.Response.Headers["X-Audio-Channels"] = Channels.ToString();
            ctx.Response.Headers["X-Audio-Format"] = "s16le";
            await ctx.Response.StartAsync(sessionCts.Token);

            var buf = new byte[ChunkBytes];
            var carry = 0; // 0..3 leftover bytes kept so every flushed write stays 4-byte PCM frame aligned
            var silenceKeepalive = new byte[FrameBytes]; // 1 silent stereo sample keeps bounded client readTimeout alive across pauses
            var stdout = proc.StandardOutput.BaseStream;
            var body = ctx.Response.Body;
            Task<int>? pendingRead = null;
            while (!sessionCts.IsCancellationRequested)
            {
                pendingRead ??= stdout.ReadAsync(buf, carry, buf.Length - carry, sessionCts.Token);
                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token);
                var delayTask = Task.Delay(KeepaliveIntervalMs, delayCts.Token);
                var finished = await Task.WhenAny(pendingRead, delayTask);
                if (finished == pendingRead)
                {
                    delayCts.Cancel();
                    var read = await pendingRead;
                    pendingRead = null;
                    if (read <= 0) break;
                    var total = carry + read;
                    var aligned = total & ~3;
                    if (aligned > 0)
                    {
                        await body.WriteAsync(buf.AsMemory(0, aligned), sessionCts.Token);
                        await body.FlushAsync(sessionCts.Token);
                    }
                    carry = total - aligned;
                    if (carry > 0 && aligned > 0) Buffer.BlockCopy(buf, aligned, buf, 0, carry);
                }
                else
                {
                    await delayTask;
                    if (carry == 0)
                    {
                        await body.WriteAsync(silenceKeepalive, sessionCts.Token);
                        await body.FlushAsync(sessionCts.Token);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            log.LogDebug("pc audio stream ended: {Msg}", ex.Message);
        }
        finally
        {
            sessionCts.Cancel();
            try { await optOutWatch; } catch { }
            TryKill(proc);
            await RestoreSinkIfOwnerAsync(seq, "stream ended");
            sessionCts.Dispose();
        }
    }

    private async Task RestoreSinkIfOwnerAsync(long seq, string reason)
    {
        try
        {
            await _sinkSwitchGate.WaitAsync(CancellationToken.None);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        try
        {
            int? restoreSink = null;
            lock (_gate)
            {
                if (seq == _sessionSeq)
                {
                    KillProcessLocked();
                    restoreSink = _previousSinkId;
                    _previousSinkId = null;
                    _streaming = false;
                    _target = "pc";
                    _activeCts = null;
                }
            }
            if (restoreSink is { } prev)
            {
                await RunToolAsync("wpctl", CancellationToken.None, "set-default", prev.ToString());
                await MoveActiveSinkInputsAsync("@DEFAULT_SINK@", CancellationToken.None);
                log.LogInformation("pc audio output restored to computer sink {SinkId} ({Reason})", prev, reason);
            }
        }
        finally
        {
            _sinkSwitchGate.Release();
        }
    }

    private void StopActive(string reason)
    {
        CancellationTokenSource? cts;
        long stopSeq;
        lock (_gate)
        {
            stopSeq = ++_sessionSeq;
            _target = "pc";
            _streaming = false;
            cts = _activeCts;
            _activeCts = null;
            KillProcessLocked();
        }
        // Cancel before acquiring _sinkSwitchGate so any in-flight wpctl/pactl helper exits immediately.
        try { cts?.Cancel(); } catch { }

        _sinkSwitchGate.Wait();
        try
        {
            int? restoreSink = null;
            lock (_gate)
            {
                if (stopSeq == _sessionSeq)
                {
                    restoreSink = _previousSinkId;
                    _previousSinkId = null;
                }
            }
            if (restoreSink is { } prev)
            {
                RunToolAsync("wpctl", CancellationToken.None, "set-default", prev.ToString()).GetAwaiter().GetResult();
                MoveActiveSinkInputsAsync("@DEFAULT_SINK@", CancellationToken.None).GetAwaiter().GetResult();
                log.LogInformation("pc audio output restored to computer sink {SinkId} ({Reason})", prev, reason);
            }
        }
        finally
        {
            _sinkSwitchGate.Release();
        }
    }

    private void KillProcessLocked()
    {
        var p = _activeProc;
        _activeProc = null;
        TryKill(p);
    }

    private static void TryKill(Process? p)
    {
        if (p is null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        try { p.Dispose(); } catch { }
    }

    private static Process? StartCaptureProcess()
    {
        var exe = FindTool("pw-cat");
        if (exe is null) return null;
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("--record");
        psi.ArgumentList.Add("--raw");
        psi.ArgumentList.Add("--format=s16");
        psi.ArgumentList.Add($"--rate={SampleRate}");
        psi.ArgumentList.Add($"--channels={Channels}");
        psi.ArgumentList.Add("--latency=40ms");
        psi.ArgumentList.Add("-P");
        psi.ArgumentList.Add($"{{ media.class=Audio/Sink node.name=\"{SinkNodeName}\" node.description=\"PhoneBox (Phone)\" }}");
        psi.ArgumentList.Add("-");
        try
        {
            var p = Process.Start(psi);
            if (p is not null) _ = p.StandardError.ReadToEndAsync();
            return p;
        }
        catch { return null; }
    }

    private static async Task<int?> WaitForSinkNodeIdAsync(string nodeName, CancellationToken ct)
    {
        for (var i = 0; i < 20 && !ct.IsCancellationRequested; i++)
        {
            var dump = await RunToolAsync("pw-dump", ct);
            if (ParseSinkNodeId(dump, nodeName) is { } id) return id;
            await Task.Delay(100, ct);
        }
        return null;
    }

    internal static int? ParseDefaultSinkId(string? wpctlInspectOutput)
    {
        if (string.IsNullOrWhiteSpace(wpctlInspectOutput)) return null;
        var first = wpctlInspectOutput.Split('\n', 2)[0].Trim();
        // Format: "id 57, type PipeWire:Interface:Node"
        if (!first.StartsWith("id ", StringComparison.Ordinal)) return null;
        var rest = first[3..];
        var comma = rest.IndexOf(',');
        var num = comma > 0 ? rest[..comma].Trim() : rest.Trim();
        return int.TryParse(num, out var id) && id > 0 ? id : null;
    }

    internal static int? ParseSinkNodeId(string? pwDumpJson, string nodeName)
    {
        if (string.IsNullOrWhiteSpace(pwDumpJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(pwDumpJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number) continue;
                if (!item.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object) continue;
                if (!info.TryGetProperty("props", out var props) || props.ValueKind != JsonValueKind.Object) continue;
                if (props.TryGetProperty("node.name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                    && string.Equals(nameEl.GetString(), nodeName, StringComparison.Ordinal))
                    return idEl.GetInt32();
            }
        }
        catch { }
        return null;
    }

    /// <summary>Parses numeric PulseAudio / PipeWire sink-input IDs from <c>pactl list short sink-inputs</c>.</summary>
    internal static IReadOnlyList<int> ParsePactlSinkInputIds(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return [];
        var ids = new List<int>();
        foreach (var raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var end = 0;
            while (end < line.Length && char.IsDigit(line[end])) end++;
            if (end > 0 && (end == line.Length || char.IsWhiteSpace(line[end]))
                && int.TryParse(line[..end], out var id) && id > 0)
            {
                ids.Add(id);
            }
        }
        return ids;
    }

    private static async Task MoveActiveSinkInputsAsync(string targetSink, CancellationToken ct)
    {
        if (FindTool("pactl") is null) return;
        var list = await RunToolAsync("pactl", ct, "list", "short", "sink-inputs");
        foreach (var id in ParsePactlSinkInputIds(list))
        {
            if (ct.IsCancellationRequested) break;
            await RunToolAsync("pactl", ct, "move-sink-input", id.ToString(), targetSink);
        }
    }

    private static async Task<int?> ReadDefaultSinkIdAsync(CancellationToken ct)
    {
        var inspect = await RunToolAsync("wpctl", ct, "inspect", "@DEFAULT_AUDIO_SINK@");
        if (inspect is null || inspect.Contains(SinkNodeName, StringComparison.Ordinal)) return null;
        return ParseDefaultSinkId(inspect);
    }

    private static async Task<string?> RunToolAsync(string tool, CancellationToken ct, params string[] args)
    {
        var exe = FindTool(tool);
        if (exe is null) return null;
        Process? p = null;
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            p = Process.Start(psi);
            if (p is null) return null;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(ToolTimeoutMs);
            var outTask = p.StandardOutput.ReadToEndAsync(linked.Token);
            var errTask = p.StandardError.ReadToEndAsync(linked.Token);
            await p.WaitForExitAsync(linked.Token);
            var stdout = await outTask;
            try { await errTask; } catch { }
            return p.ExitCode == 0 ? stdout : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryKill(p);
            throw;
        }
        catch
        {
            TryKill(p);
            return null;
        }
        finally
        {
            try { p?.Dispose(); } catch { }
        }
    }

    private static string? FindTool(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var full = Path.Combine(dir, name);
            if (File.Exists(full)) return full;
        }
        foreach (var dir in new[] { "/usr/bin", "/usr/local/bin" })
        {
            var full = Path.Combine(dir, name);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        StopActive("agent shutting down");
        _sinkSwitchGate.Dispose();
    }
}
