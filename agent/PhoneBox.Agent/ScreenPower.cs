using System.Diagnostics;

namespace PhoneBox.Agent;

/// <summary>What builtin:screens needs from the computer.</summary>
internal interface IScreenNative
{
    /// <summary>VCP 0xD6 on every monitor; Ddc is false where the monitor did not take it.</summary>
    IReadOnlyList<(string Device, bool Ddc)> Power(bool on);
    void Cover(IReadOnlyList<string> devices);
    void Uncover();
    void DisplayOff();
    void DisplayOn();
}

/// <summary>builtin:screens: monitors off, back on by the key or the computer's input.</summary>
public sealed class ScreenPower
{
    // input this soon after the key is not the user coming back
    private const double Slack = 1.0;

    private readonly IScreenNative? _native;
    private readonly Func<double> _idleSeconds;
    private readonly TimeSpan _poll;
    private readonly Lock _gate = new();
    private CancellationTokenSource? _watch;
    private volatile bool _off;
    private bool _dpms, _covered;

    internal ScreenPower(IScreenNative? native, Func<double>? idleSeconds = null, TimeSpan? poll = null)
    {
        _native = native;
        _idleSeconds = idleSeconds ?? Idle.Seconds;
        _poll = poll ?? TimeSpan.FromMilliseconds(250);
    }

    public static ScreenPower Create() =>
#if WINDOWS
        new(new WindowsScreenNative());
#else
        new(null);
#endif

    public bool Supported => _native is not null;

    public bool Off => _off;

    public void Toggle()
    {
        if (_native is null) throw new InvalidOperationException("builtin:screens works on Windows; use builtin:monitor-off here");
        lock (_gate)
        {
            if (_off) TurnOn(_native, tapped: true);
            else TurnOff(_native);
        }
    }

    private void TurnOff(IScreenNative native)
    {
        var monitors = native.Power(false);
        var refused = monitors.Where(m => !m.Ddc).Select(m => m.Device).ToArray();
        // Windows' display off can unplug a DisplayPort monitor for good: last resort
        if (refused.Length == monitors.Count) { native.DisplayOff(); _dpms = true; }
        else if (refused.Length > 0) { native.Cover(refused); _covered = true; }
        _off = true;
        var watch = _watch = new CancellationTokenSource();
        var since = Stopwatch.GetTimestamp();
        _ = Task.Run(() => WatchInput(native, watch, since));
    }

    private void TurnOn(IScreenNative native, bool tapped)
    {
        _watch?.Cancel();
        _watch = null;
        native.Power(true);
        if (_covered) native.Uncover();
        // input already woke what Windows turned off
        if (_dpms && tapped) native.DisplayOn();
        _covered = _dpms = false;
        _off = false;
    }

    private async Task WatchInput(IScreenNative native, CancellationTokenSource watch, long since)
    {
        try
        {
            while (true)
            {
                await Task.Delay(_poll, watch.Token);
                if (_idleSeconds() + Slack >= Stopwatch.GetElapsedTime(since).TotalSeconds) continue;
                lock (_gate)
                    if (ReferenceEquals(_watch, watch)) TurnOn(native, tapped: false);
                return;
            }
        }
        catch (OperationCanceledException) { }
        finally { watch.Dispose(); }
    }
}
