using System.Collections.Concurrent;
using System.Diagnostics;

namespace PhoneBox.Agent;

/// <summary>The screen as live H.264 in fragmented MP4 for a Camera widget's enlarged picture.</summary>
public sealed class ScreenVideo(ConfigStore config, CameraFeeds cameras, ILogger<ScreenVideo> log)
{
    public const int Fps = 30, MaxStreams = 2, MaxWidth = 1920;

    /// <summary>The panel steps down this ladder while the picture arrives late, and back up when the link allows.</summary>
    internal static readonly (int Width, int Kbps, int Fps)[] Levels = [(1920, 8000, 30), (1600, 4000, 30), (1280, 2000, 30), (960, 1000, 20)];
    private int _streams;
    private readonly ConcurrentDictionary<string, Lazy<string[]?>> _encoders = new();

    // fastest first; each is tried once on a tiny picture, since a listed encoder may have no device behind it.
    // No QSV: on an Intel laptop it ran at 2 frames a second from a screen capture, where Media Foundation ran at 28
    internal static IEnumerable<string[]> Candidates(int keyEvery)
    {
        var g = keyEvery.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (OperatingSystem.IsWindows())
        {
            yield return ["-c:v", "h264_nvenc", "-preset", "p1", "-tune", "ull", "-zerolatency", "1", "-b:v", "8M", "-bf", "0", "-g", g];
            yield return ["-c:v", "h264_amf", "-usage", "ultralowlatency", "-quality", "speed", "-b:v", "8M", "-bf", "0", "-g", g];
            yield return ["-c:v", "h264_mf", "-hw_encoding", "1", "-scenario", "display_remoting", "-b:v", "8M", "-g", g];
        }
        if (OperatingSystem.IsMacOS())
            yield return ["-c:v", "h264_videotoolbox", "-realtime", "1", "-b:v", "8M", "-bf", "0", "-g", g];
        yield return ["-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-crf", "26", "-g", g];
    }

    /// <summary>The probed encoder held to a level's bit rate: its own rate control where it has one, a cap on x264's quality mode.</summary>
    internal static string[] ForLevel(string[] encoder, int level)
    {
        var (_, kbps, fps) = Levels[Math.Clamp(level, 0, Levels.Length - 1)];
        var rate = N(kbps) + "k";
        var args = encoder.ToList();
        var g = args.IndexOf("-g");
        if (g >= 0) args[g + 1] = N(fps * 2);
        var b = args.IndexOf("-b:v");
        if (b >= 0) { args[b + 1] = rate; args.AddRange(["-maxrate", rate, "-bufsize", N(kbps / 2) + "k"]); }
        else args.AddRange(["-maxrate", rate, "-bufsize", N(kbps / 2) + "k"]);
        return [.. args];
    }

    internal static string[] Arguments(DisplayRect? area, int? output, string[] encoder, int level = 0)
    {
        var (width, _, fps) = Levels[Math.Clamp(level, 0, Levels.Length - 1)];
        var f = fps.ToString(System.Globalization.CultureInfo.InvariantCulture);
        encoder = ForLevel(encoder, level);
        string[] input;
        // fast_bilinear: the default scaler held a 4K display to about 32 frames a second
        var filter = $"scale='min({width},iw)':-2:flags=fast_bilinear,format=nv12";
        if (output is { } o)
        {
            // Desktop Duplication: several times faster than GDI on a large display
            input = ["-f", "lavfi", "-i", $"ddagrab=output_idx={o}:framerate={f}:draw_mouse=1"];
            filter = "hwdownload,format=bgra," + filter;
        }
        else
        {
            string[] region = area is { } a ? ["-offset_x", N(a.X), "-offset_y", N(a.Y), "-video_size", $"{N(a.Width)}x{N(a.Height)}"] : [];
            input = ["-f", "gdigrab", "-framerate", f, .. region, "-i", "desktop"];
        }
        return ["-hide_banner", "-loglevel", "error", "-nostdin", .. input, "-vf", filter, .. encoder, "-an", "-movflags", "empty_moov+default_base_moof+frag_every_frame", "-flush_packets", "1", "-f", "mp4", "pipe:1"];
    }

    private static string N(int v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private string[]? Encoder(string ffmpeg) => _encoders.GetOrAdd(ffmpeg, path => new Lazy<string[]?>(() =>
    {
        foreach (var e in Candidates(Fps * 2))
        {
            string[] args = ["-hide_banner", "-loglevel", "error", "-nostdin", "-f", "lavfi", "-i", "color=c=black:s=640x360:r=30",
                "-frames:v", "5", "-vf", "format=nv12", .. e, "-f", "null", "-"];
            if (Probe(path, args)) { log.LogInformation("screen video: encoding with {Encoder}", e[1]); return e; }
        }
        log.LogWarning("screen video: this ffmpeg has no H.264 encoder that works here");
        return null;
    })).Value;

    private static bool Probe(string ffmpeg, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return false;
            _ = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000)) { try { p.Kill(entireProcessTree: true); } catch { } return false; }
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    public (int Status, string State) Allowed(string? deviceId, string? widgetKey, CameraRoute route) =>
        cameras.DesktopAllowed(deviceId, widgetKey, route);

    /// <summary>Streams until the panel hangs up, or until the screen may no longer be shown to it.</summary>
    public async Task Stream(HttpResponse res, string? deviceId, string? widgetKey, CameraRoute route, int display, int level,
        CancellationToken ct)
    {
        if (Interlocked.Increment(ref _streams) > MaxStreams)
        {
            Interlocked.Decrement(ref _streams);
            res.StatusCode = 503;
            await res.WriteAsJsonAsync(new { state = "busy" }, ct);
            return;
        }
        try
        {
            if (CameraFeeds.FindFfmpeg(config.Get().Cameras.Ffmpeg) is not { } ffmpeg || Encoder(ffmpeg) is not { } encoder)
            {
                res.StatusCode = 503;
                await res.WriteAsJsonAsync(new { state = "no-video" }, ct);
                return;
            }
            // an unplugged display shows the whole desktop, like the pictures do
            var area = display > 0 ? DisplayLayout.Area(display) : null;
            var output = area is { } a ? DisplayLayout.CaptureOutput(a) : null;
            res.ContentType = "video/mp4";
            res.Headers.CacheControl = "no-store";
            res.Headers["X-Content-Type-Options"] = "nosniff";
            await res.StartAsync(ct);
            // Desktop Duplication can refuse a display it does list (another graphics card, a secure desktop): GDI then
            if (!await Run(ffmpeg, Arguments(area, output, encoder, level), res, deviceId, widgetKey, route, ct) && output is not null
                && !ct.IsCancellationRequested)
                await Run(ffmpeg, Arguments(area, null, encoder, level), res, deviceId, widgetKey, route, ct);
        }
        finally { Interlocked.Decrement(ref _streams); }
    }

    private async Task<bool> Run(string ffmpeg, string[] args, HttpResponse res, string? deviceId, string? widgetKey, CameraRoute route,
        CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p is null) return false;
        if (OperatingSystem.IsWindows()) JobObject.Track(p);
        string? lastError = null;
        var errors = Task.Run(async () =>
        {
            try { while (await p.StandardError.ReadLineAsync() is { } line) if (line.Length > 0) lastError = line.Length > 500 ? line[..500] : line; }
            catch { }
        });
        // turning the screen switch (or Wi-Fi sharing) off ends the stream within a second
        var watch = Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await Task.Delay(1000, stop.Token);
                    if (Allowed(deviceId, widgetKey, route).Status != 200) { stop.Cancel(); break; }
                }
            }
            catch (OperationCanceledException) { }
        });
        var sent = false;
        try
        {
            var buf = new byte[64 * 1024];
            int n;
            while ((n = await p.StandardOutput.BaseStream.ReadAsync(buf, stop.Token)) > 0)
            {
                await res.Body.WriteAsync(buf.AsMemory(0, n), stop.Token);
                await res.Body.FlushAsync(stop.Token);
                sent = true;
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { } // the panel hung up
        finally
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            stop.Cancel();
            await Task.WhenAll(errors, watch).ConfigureAwait(false);
        }
        if (!sent && lastError is not null) log.LogWarning("screen video: ffmpeg stopped: {Error}", lastError);
        return sent;
    }
}
