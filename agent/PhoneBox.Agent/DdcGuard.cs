namespace PhoneBox.Agent;

/// <summary>
/// Keeps DDC/CI off after it took the computer down. With some monitors and graphics drivers, Windows' own DDC/CI read
/// stops the system with a blue screen (0x139 in win32kfull's DdcciGetVCPFeature), and the agent, started again at
/// login, would ask again within a minute. A state file says when a DDC/CI call is running; when the agent starts and the
/// file still names a call that began before the computer started, that call never returned, so DDC/CI stays off until
/// the user deletes the off file. A call cut short by the agent's own exit, with no restart of the computer, is not one.
/// </summary>
internal sealed class DdcGuard
{
    internal const string StateName = "ddc-state";
    internal const string OffName = "ddc-off";
    private const string Idle = "idle";
    private const string Running = "running ";

    private readonly string _state, _off;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan> _uptime;
    private readonly ILogger? _log;
    private readonly Lock _gate = new();
    private bool? _allowed;
    private int _calls;

    internal static ILogger? Log;
    private static readonly Lazy<DdcGuard> SharedGuard = new(() => new DdcGuard(AppPaths.LocalDir,
        () => DateTimeOffset.UtcNow, () => TimeSpan.FromMilliseconds(Environment.TickCount64), Log));
    internal static DdcGuard Shared => SharedGuard.Value;

    internal DdcGuard(string dir, Func<DateTimeOffset> now, Func<TimeSpan> uptime, ILogger? log = null)
    {
        _state = Path.Combine(dir, StateName);
        _off = Path.Combine(dir, OffName);
        _now = now;
        _uptime = uptime;
        _log = log;
    }

    /// <summary>Whether DDC/CI may be used. Decided once, at the first call after the agent starts.</summary>
    internal bool Allowed
    {
        get { lock (_gate) return _allowed ??= Check(); }
    }

    /// <summary>Runs one DDC/CI call, or returns <paramref name="off"/> without running it while DDC/CI is off.</summary>
    internal T Run<T>(Func<T> call, T off)
    {
        lock (_gate)
        {
            if (!(_allowed ??= Check())) return off;
            if (_calls++ == 0) Write(Running + _now().UtcTicks);
        }
        try { return call(); }
        finally
        {
            lock (_gate) if (--_calls == 0) Write(Idle);
        }
    }

    private bool Check()
    {
        try
        {
            if (File.Exists(_off)) { _log?.LogInformation("DDC/CI is off since a call stopped the computer; delete {Path} to try it again", _off); return false; }
            var text = File.Exists(_state) ? File.ReadAllText(_state).Trim() : Idle;
            if (text.StartsWith(Running, StringComparison.Ordinal)
                && long.TryParse(text.AsSpan(Running.Length), out var ticks)
                && ticks is > 0 && ticks <= DateTimeOffset.MaxValue.UtcTicks
                && new DateTimeOffset(ticks, TimeSpan.Zero) < _now() - _uptime())
            {
                var started = new DateTimeOffset(ticks, TimeSpan.Zero);
                File.WriteAllText(_off, $"DDC/CI was turned off: the computer restarted during a DDC/CI call (monitor brightness or screen power) that started at {started:u}.{Environment.NewLine}Delete this file and restart PhoneBox to use DDC/CI again.{Environment.NewLine}");
                _log?.LogWarning("The computer restarted during a DDC/CI call that started at {Started:u}; DDC/CI stays off (monitor brightness, screen power). Delete {Path} to try it again", started, _off);
                Write(Idle);
                return false;
            }
            if (text != Idle) Write(Idle);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.LogDebug(ex, "DDC/CI guard could not read its state");
            return true;
        }
    }

    // written through to the disk: a blue screen right after this line must still find it at the next start
    private void Write(string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_state)!);
            using var file = new FileStream(_state, FileMode.Create, FileAccess.Write, FileShare.Read, 256, FileOptions.WriteThrough);
            var bytes = System.Text.Encoding.ASCII.GetBytes(text);
            file.Write(bytes);
            file.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.LogDebug(ex, "DDC/CI guard could not write its state");
        }
    }
}
