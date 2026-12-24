using System.Diagnostics;

namespace PhoneBox.Agent;

/// <summary>Bounded execution for optional tools. Cancellation also reaps the process tree.</summary>
internal static class ToolProcess
{
    private const int ErrorTailBytes = 4096;

    public static string? Find(string tool) => Find(tool, Environment.GetEnvironmentVariable("PATH"), OperatingSystem.IsWindows(), CanStart);

    internal static string? Find(string tool, string? pathEnv, bool isWindows, Func<string, bool> canStart)
    {
        var names = isWindows
            ? (tool.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? new[] { tool } : new[] { tool + ".exe", tool })
            : [tool];
        var dirs = (pathEnv ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(isWindows ? [] : new[] { "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin" });
        // A file that cannot be started (no execute bit) is skipped, as when the system walks PATH, and a relative PATH entry
        // gives an absolute path, so the result does not depend on the working directory when it is started later.
        var found = dirs.SelectMany(d => names.Select(n => Path.Combine(d.Trim('"', ' '), n))).FirstOrDefault(canStart);
        return found is null ? null : Path.GetFullPath(found);
    }

    internal static bool CanStart(string path)
    {
        if (!File.Exists(path)) return false;
        if (OperatingSystem.IsWindows()) return true;
        try { return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal sealed record Result(int ExitCode, string Output, string Error)
    {
        internal bool StdoutTruncated { get; init; }
        internal byte? ErrorContinuationByte { get; init; }
        internal string? ErrorTail { get; init; }
    }

    /// <summary>
    /// No adb is started while Windows ends the session: a process started then cannot initialize and Windows shows
    /// "adb.exe - Application Error (0xc0000142)" (#179, #1658). Every adb the agent starts goes through here or through
    /// <see cref="AdbReverse.Adb(string, IEnumerable{string}, CancellationToken, bool)"/>, so one check covers them all (the
    /// updater, Wi-Fi ADB, the phone mic's push, the server restart); callers already handle an IOException from a tool.
    /// </summary>
    internal static void RefuseAdbWhileSessionEnds(string? file)
    {
        if (file is not null && Path.GetFileNameWithoutExtension(file).Equals("adb", StringComparison.OrdinalIgnoreCase) && AdbReverse.SessionEnding)
            throw new IOException("the session is ending: adb is not started");
    }

    public static Task<Result> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct) => RunAsync(start, timeout, ct, null);

    /// <param name="stdin">Text written to the program's standard input before it is closed; null leaves the input alone.</param>
    public static Task<Result> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct, string? stdin) =>
        RunCoreAsync(start, timeout, ct, stdin, maxBytesPerStream: null);

    internal delegate Process? Launcher(ProcessStartInfo start, CancellationToken ct);

    internal static Task<Result> RunBoundedAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct, int maxBytesPerStream,
        Launcher? launch = null) =>
        RunWithDeadlineAsync(token => RunCoreAsync(start, Timeout.InfiniteTimeSpan, token, stdin: null, maxBytesPerStream, launch), timeout, ct);

    internal static async Task<Result> RunWithDeadlineAsync(Func<CancellationToken, Task<Result>> run, TimeSpan timeout, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        var token = deadline.Token;
        // Process.Start is synchronous; launching and reaping must both be outside the caller's wait.
        var work = Task.Run(() => run(token), token);
        try
        {
            var result = await work.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            _ = work.ContinueWith(static failed => { _ = failed.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException("Process timed out");
        }
    }

    private static async Task<Result> RunCoreAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct,
        string? stdin, int? maxBytesPerStream, Launcher? launch = null)
    {
        ct.ThrowIfCancellationRequested();
        // A Finder-launched macOS app (and a Linux user service) gets a short PATH without Homebrew's folders, so a bare tool
        // name such as "gh" would not start although it works in a terminal (#1770). Find() also looks in the usual folders.
        if (!OperatingSystem.IsWindows() && start.FileName.Length > 0 && !start.FileName.Contains('/') && Find(start.FileName) is { } found)
            start.FileName = found;
        RefuseAdbWhileSessionEnds(start.FileName);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.RedirectStandardInput = stdin is not null;
        start.WorkingDirectory = AppPaths.NeutralCwd;
        if (maxBytesPerStream is not null) ct.ThrowIfCancellationRequested();
        using var process = (launch is null ? Process.Start(start) : launch(start, ct))
            ?? throw new IOException("Could not start " + start.FileName);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        var output = ReadAsync(process.StandardOutput, maxBytesPerStream, keepTail: false, deadline.Token);
        var error = ReadAsync(process.StandardError, maxBytesPerStream, keepTail: true, deadline.Token);
        try
        {
            if (stdin is not null)
            {
                // inside the deadline: a program that never reads its input must not hold the caller for ever
                try { await process.StandardInput.WriteAsync(stdin.AsMemory(), deadline.Token); await process.StandardInput.FlushAsync(deadline.Token); process.StandardInput.Close(); }
                catch (IOException) { } // the program ended before it read everything: its exit code says why
            }
            await process.WaitForExitAsync(deadline.Token);
            await Task.WhenAll(output, error).WaitAsync(deadline.Token);
            var stdout = await output;
            var stderr = await error;
            return new Result(process.ExitCode, stdout.Text, stderr.Text)
            {
                StdoutTruncated = stdout.Truncated,
                ErrorContinuationByte = stderr.ContinuationByte,
                ErrorTail = stderr.Tail,
            };
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            // bounded too: a child that outlived the kill could keep the pipes open
            try { await Task.WhenAll(output, error).WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException) { }
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException(Path.GetFileName(start.FileName) + " timed out");
        }
        finally
        {
            // Process.Dispose leaves the redirected streams it handed out open until they are collected: a tool polled
            // every second (pactl, playerctl) would hold two pipes per call until the next GC
            Close(process.StandardOutput);
            Close(process.StandardError);
            if (start.RedirectStandardInput) Close(process.StandardInput);
        }
    }

    private static async Task<(string Text, bool Truncated, string? Tail, byte? ContinuationByte)> ReadAsync(StreamReader reader, int? maxBytes,
        bool keepTail, CancellationToken ct)
    {
        if (maxBytes is not int limit)
            return (await reader.ReadToEndAsync(ct), false, null, null);

        var buffer = new byte[limit + 1];
        var stream = reader.BaseStream;
        var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        if (count <= limit)
            return (reader.CurrentEncoding.GetString(buffer, 0, count), false, null, null);

        var prefix = reader.CurrentEncoding.GetString(buffer, 0, limit);
        if (!keepTail)
        {
            await stream.CopyToAsync(Stream.Null, 4096, ct);
            return (prefix, true, null, null);
        }

        // Keep only the end of oversized stderr, where gh prints the final HTTP diagnostic.
        var tailLength = Math.Min(count, ErrorTailBytes + 1);
        var tail = buffer.AsSpan(count - tailLength, tailLength).ToArray();
        var chunk = new byte[tail.Length];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) != 0)
        {
            tail.AsSpan(read).CopyTo(tail);
            chunk.AsSpan(0, read).CopyTo(tail.AsSpan(tail.Length - read));
        }

        // Prevent a mid-line cut from looking like the start of a new diagnostic.
        var boundary = tail[0] == '\n' ? "" : "\0";
        var lineContinues = !prefix.EndsWith('\n') && buffer[limit] != '\n' && buffer[limit] != '\r';
        return (prefix, true, boundary + reader.CurrentEncoding.GetString(tail, 1, tail.Length - 1), lineContinues ? buffer[limit] : null);
    }

    private static void Close(IDisposable stream)
    {
        try { stream.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }
}
