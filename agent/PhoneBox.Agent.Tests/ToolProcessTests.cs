using System.Diagnostics;
using System.Text;
using PhoneBox.Agent;
using Xunit;

// Starts real processes against a deadline: run apart from other collections, so a busy two-core runner cannot
// push a child's start past it (see ShTests).
[Collection("Process deadline")]
public sealed class ToolProcessTests
{
    private static ProcessStartInfo Shell(string windows, string unix)
    {
        var info = new ProcessStartInfo(OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe") : "/bin/sh");
        foreach (var arg in OperatingSystem.IsWindows() ? new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", windows } : new[] { "-c", unix }) info.ArgumentList.Add(arg);
        return info;
    }

    [Fact]
    public async Task DrainsBothStreamsAndReportsFailure()
    {
        var result = await ToolProcess.RunAsync(Shell("[Console]::Out.Write('hello'); [Console]::Error.Write('failed'); exit 7", "printf hello; printf failed >&2; exit 7"), TimeSpan.FromSeconds(30), default);
        Assert.Equal(7, result.ExitCode);
        Assert.Equal("hello", result.Output);
        Assert.Equal("failed", result.Error);
    }

    [Theory]
    [InlineData(65536, false)]
    [InlineData(262144, true)]
    public async Task BoundedCaptureLimitsBytesAndDrainsBothStreams(int bytes, bool truncated)
    {
        var start = Shell(
            $"[Console]::Out.Write(('a' * {bytes})); [Console]::Error.Write(('b' * {bytes})); exit 7",
            $"head -c {bytes} /dev/zero | tr '\\000' 'a'; head -c {bytes} /dev/zero | tr '\\000' 'b' >&2; exit 7");
        start.StandardOutputEncoding = start.StandardErrorEncoding = Encoding.UTF8;
        var result = await ToolProcess.RunBoundedAsync(start, TimeSpan.FromSeconds(15), default, 65536);

        Assert.Equal(7, result.ExitCode);
        Assert.Equal(new string('a', 65536), result.Output);
        Assert.Equal(new string('b', 65536), result.Error);
        Assert.Equal(truncated, result.StdoutTruncated);
        Assert.Equal(truncated, result.ErrorTail is not null);
    }

    [Fact]
    public async Task BoundedDeadlineIncludesSynchronousLaunch()
    {
        using var releaseLaunch = new ManualResetEventSlim();
        var launchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launchExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var elapsed = Stopwatch.StartNew();
        try
        {
            var run = ToolProcess.RunWithDeadlineAsync(_ =>
            {
                launchStarted.SetResult();
                releaseLaunch.Wait(TimeSpan.FromSeconds(5));
                launchExited.SetResult();
                return Task.FromResult(new ToolProcess.Result(0, "", ""));
            }, TimeSpan.FromMilliseconds(200), default);

            await Assert.ThrowsAsync<TimeoutException>(() => run);
            Assert.True(launchStarted.Task.IsCompletedSuccessfully);
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(2), $"Elapsed: {elapsed.Elapsed}");
        }
        finally
        {
            releaseLaunch.Set();
            if (launchStarted.Task.IsCompletedSuccessfully) await launchExited.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    [Fact]
    public async Task CallerCancellationWinsOverSlowCleanupThatThrowsTimeout()
    {
        using var caller = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new TaskCompletionSource<ToolProcess.Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = ToolProcess.RunWithDeadlineAsync(async ct =>
        {
            using var registration = ct.Register(() => cleanupStarted.TrySetResult());
            started.SetResult();
            return await cleanup.Task;
        }, TimeSpan.FromSeconds(10), caller.Token);

        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            caller.Cancel();
            await cleanupStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(caller.Token, failure.CancellationToken);
        }
        finally { cleanup.TrySetException(new TimeoutException("Delayed process cleanup")); }
    }

    [Fact]
    public async Task ItsPipesAreClosedWhenItReturns()
    {
        if (!OperatingSystem.IsLinux()) return; // counted through /proc
        static int Pipes() => Directory.GetFiles("/proc/self/fd").Count(f =>
        {
            try { return new FileInfo(f).LinkTarget?.StartsWith("pipe:", StringComparison.Ordinal) == true; }
            catch (IOException) { return false; } // closed while listed
        });
        var info = Shell("", "printf hello; printf failed >&2");
        await ToolProcess.RunAsync(info, TimeSpan.FromSeconds(30), default); // the runtime's own pipes, made once
        var before = Pipes();
        for (var i = 0; i < 20; i++) await ToolProcess.RunAsync(info, TimeSpan.FromSeconds(30), default);
        // left to the collector, the 20 runs would hold 40 (stdout and stderr each); a little room for the runtime's own
        Assert.InRange(Pipes() - before, int.MinValue, 4);
    }

    [Fact]
    public async Task TimeoutTerminatesTheChildAndCancellationRemainsCancellation()
    {
        var marker = Path.Combine(Path.GetTempPath(), "pb-process-" + Guid.NewGuid());
        try
        {
            await Assert.ThrowsAsync<TimeoutException>(() => ToolProcess.RunAsync(Shell(
                $"[IO.File]::WriteAllText('{marker}', [string]$PID); Start-Sleep -Seconds 60",
                $"echo $$ > '{marker}'; exec sleep 60"), TimeSpan.FromSeconds(8), default));
            Assert.True(File.Exists(marker), "The child must have started before timing out");
            var pid = int.Parse(File.ReadAllText(marker).Trim());
            var alive = false;
            try { using var child = Process.GetProcessById(pid); alive = !child.HasExited; } catch (ArgumentException) { }
            Assert.False(alive);
            using var ct = new CancellationTokenSource(); ct.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ToolProcess.RunAsync(Shell("Start-Sleep 60", "sleep 60"), TimeSpan.FromSeconds(30), ct.Token));
        }
        finally { File.Delete(marker); }
    }

    [Fact]
    public async Task GitHubCliOutputIsReadAsUtf8()
    {
        // "relatório ✓" as UTF-8 bytes, written raw so the child's own console encoding plays no part (#1203)
        var start = Shell(
            "$b = [byte[]](114,101,108,97,116,195,179,114,105,111,32,226,156,147); $o = [Console]::OpenStandardOutput(); $o.Write($b, 0, $b.Length); $o.Flush()",
            @"printf 'relat\303\263rio \342\234\223'");
        Assert.Equal("relatório ✓", await GitHubMonitor.RunGh(start, default));
        // the default differs per machine (code page, console or not), so check the choice itself as well
        Assert.Equal(Encoding.UTF8.WebName, start.StandardOutputEncoding?.WebName);
        Assert.Empty(start.StandardOutputEncoding!.GetPreamble());
    }

    [Fact]
    public async Task CancellingGitHubRefreshReapsTheCli()
    {
        var marker = Path.Combine(Path.GetTempPath(), "pb-gh-process-" + Guid.NewGuid());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var start = Shell(
            $"[IO.File]::WriteAllText('{marker}', [string]$PID); Start-Sleep -Seconds 60",
            $"echo $$ > '{marker}'; exec sleep 60");
        start.UseShellExecute = false;
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        int pid = 0;
        try
        {
            var refresh = GitHubMonitor.RunGh(start, cancellation.Token);
            while (pid == 0)
            {
                // the child may still be writing it (PowerShell holds the file without sharing): try again then
                if (File.Exists(marker))
                    try { int.TryParse((await File.ReadAllTextAsync(marker, cancellation.Token)).Trim(), out pid); }
                    catch (IOException) { }
                if (pid == 0) await Task.Delay(20, cancellation.Token);
            }
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
            Assert.False(IsAlive(pid), "GitHub CLI survived cancellation");
        }
        finally
        {
            if (pid > 0 && IsAlive(pid))
            {
                try { using var child = Process.GetProcessById(pid); child.Kill(entireProcessTree: true); }
                catch (ArgumentException) { }
            }
            try { File.Delete(marker); } catch (IOException) { }
        }

        static bool IsAlive(int id)
        {
            try { using var process = Process.GetProcessById(id); return !process.HasExited; }
            catch (ArgumentException) { return false; }
        }
    }


    [Fact]
    public void FindSkipsAFileThatCannotBeStarted()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("phonebox-find-").FullName;
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "first"));
            Directory.CreateDirectory(Path.Combine(root, "second"));
            var plain = Path.Combine(root, "first", "pbfaketool");
            var runnable = Path.Combine(root, "second", "pbfaketool");
            File.WriteAllText(plain, "#!/bin/sh\n");
            File.WriteAllText(runnable, "#!/bin/sh\n");
            File.SetUnixFileMode(plain, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.SetUnixFileMode(runnable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("PATH", Path.Combine(root, "first") + Path.PathSeparator + Path.Combine(root, "second"));
            Assert.Equal(runnable, ToolProcess.Find("pbfaketool"));
            File.SetUnixFileMode(plain, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Assert.Equal(plain, ToolProcess.Find("pbfaketool"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void NvidiaSmiUsesTheFoundPathAndFallsBackToTheBareName()
    {
        Assert.Equal("/usr/bin/nvidia-smi", SystemMonitor.NvidiaSmi(t => t == "nvidia-smi" ? "/usr/bin/nvidia-smi" : null));
        Assert.Equal("nvidia-smi", SystemMonitor.NvidiaSmi(_ => null));
    }
}
