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
    private const int ChunkBytes = 3840; // 20 ms of 48 kHz, 16-bit signed LE, stereo PCM

    private readonly Lock _gate = new();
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
    /// (<see cref="ControlDeck.ListeningAllowed"/>) and at least one enabled Now playing widget on an enabled page.
    /// </summary>
    public static bool IsAllowed(AgentConfig cfg) =>
        ControlDeck.ListeningAllowed(cfg) && cfg.Widgets(enabledPagesOnly: true).Any(w => w.Type == ControlDeck.MediaWidgetType);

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

        Process? proc = null;
        int? origSink = null;
        try
        {
            origSink = ReadDefaultSinkId();
            proc = StartCaptureProcess();
            if (proc is null)
            {
                ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
                return;
            }
            lock (_gate)
            {
                if (seq != _sessionSeq || _disposed) { TryKill(proc); return; }
                _activeProc = proc;
                if (origSink is not null) _previousSinkId = origSink;
            }

            // Wait briefly for PipeWire to publish our Audio/Sink node, then make it the default output sink at 100% unity gain.
            var sinkId = await WaitForSinkNodeIdAsync(SinkNodeName, sessionCts.Token);
            if (sinkId is { } id)
            {
                RunTool("wpctl", "set-default", id.ToString());
                RunTool("wpctl", "set-mute", id.ToString(), "0");
                RunTool("wpctl", "set-volume", id.ToString(), "1.0");
                log.LogInformation("pc audio output routed to phone (virtual sink {SinkId}, previous {Prev})", id, origSink);
            }
            else
            {
                log.LogWarning("pc audio output: virtual sink {Name} did not appear in pw-dump", SinkNodeName);
            }

            ctx.Response.StatusCode = StatusCodes.Status200OK;
            ctx.Response.ContentType = "application/octet-stream";
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers["X-Audio-Rate"] = SampleRate.ToString();
            ctx.Response.Headers["X-Audio-Channels"] = Channels.ToString();
            ctx.Response.Headers["X-Audio-Format"] = "s16le";
            await ctx.Response.StartAsync(sessionCts.Token);

            var buf = new byte[ChunkBytes];
            var stdout = proc.StandardOutput.BaseStream;
            var body = ctx.Response.Body;
            // Stop within a second if the user turns off the desktop opt-in or removes the Now playing widget while streaming.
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
            try
            {
                while (!sessionCts.IsCancellationRequested)
                {
                    var read = await stdout.ReadAsync(buf.AsMemory(0, buf.Length), sessionCts.Token);
                    if (read <= 0) break;
                    await body.WriteAsync(buf.AsMemory(0, read), sessionCts.Token);
                    await body.FlushAsync(sessionCts.Token);
                }
            }
            finally
            {
                sessionCts.Cancel();
                try { await optOutWatch; } catch { }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            log.LogDebug("pc audio stream ended: {Msg}", ex.Message);
        }
        finally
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
            TryKill(proc);
            if (restoreSink is { } prev)
            {
                RunTool("wpctl", "set-default", prev.ToString());
                log.LogInformation("pc audio output restored to computer sink {SinkId}", prev);
            }
            sessionCts.Dispose();
        }
    }

    private void StopActive(string reason)
    {
        CancellationTokenSource? cts;
        int? restoreSink;
        lock (_gate)
        {
            _sessionSeq++;
            _target = "pc";
            _streaming = false;
            cts = _activeCts;
            _activeCts = null;
            KillProcessLocked();
            restoreSink = _previousSinkId;
            _previousSinkId = null;
        }
        try { cts?.Cancel(); } catch { }
        if (restoreSink is { } prev)
        {
            RunTool("wpctl", "set-default", prev.ToString());
            log.LogInformation("pc audio output restored to computer sink {SinkId} ({Reason})", prev, reason);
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
            var dump = RunTool("pw-dump");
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

    private static int? ReadDefaultSinkId()
    {
        var inspect = RunTool("wpctl", "inspect", "@DEFAULT_AUDIO_SINK@");
        if (inspect is null || inspect.Contains(SinkNodeName, StringComparison.Ordinal)) return null;
        return ParseDefaultSinkId(inspect);
    }

    private static string? RunTool(string tool, params string[] args)
    {
        var exe = FindTool(tool);
        if (exe is null) return null;
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var outTask = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(3000)) { TryKill(p); return null; }
            return p.ExitCode == 0 ? outTask.Result : null;
        }
        catch { return null; }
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
    }
}
