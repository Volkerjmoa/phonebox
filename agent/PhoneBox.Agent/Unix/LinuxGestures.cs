using System.Runtime.InteropServices;

namespace PhoneBox.Agent;

/// <summary>
/// The Trackpad widget's multi-finger gestures on Linux (#2286). Each one is played on a virtual multi-touch touchpad made
/// through <c>/dev/uinput</c>, so libinput sees an ordinary touchpad gesture and the desktop does what its own touchpad
/// gestures do (Hyprland's <c>gesture</c> lines, say): PhoneBox decides nothing about what a gesture means.
/// It needs write access to <c>/dev/uinput</c>, the same access ydotool's service has. PhoneBox never asks for root nor
/// changes permissions: without that access the gestures are ignored, with one line in the log.
/// The device exists while the Trackpad is in use: it is removed when the last Trackpad socket closes (unless a phone on USB
/// used it lately), after a minute without any Trackpad input, and when the agent stops (and by the kernel if the agent dies).
/// Everything that touches the device runs under one lock; closing the Trackpad starts a new session, and work queued in an
/// earlier one is dropped.
/// </summary>
internal static class LinuxGestures
{
    /// <summary>One input event as written to the device.</summary>
    internal readonly record struct Input(ushort Type, ushort Code, int Value);

    /// <summary>Events written together (the last one a SYN_REPORT), then a pause before the next frame.</summary>
    internal readonly record struct Frame(Input[] Events, int PauseMs);

    /// <summary>A gesture: the frames that put the fingers down and move them, and the frame that lifts them all.</summary>
    internal sealed record Plan(int Fingers, Frame[] Frames, Input[] Lift);

    // linux/input-event-codes.h
    internal const ushort EV_SYN = 0, EV_KEY = 1, EV_ABS = 3, SYN_REPORT = 0;
    internal const ushort BTN_LEFT = 0x110, BTN_TOOL_FINGER = 0x145, BTN_TOOL_QUINTTAP = 0x148, BTN_TOUCH = 0x14a,
        BTN_TOOL_DOUBLETAP = 0x14d, BTN_TOOL_TRIPLETAP = 0x14e, BTN_TOOL_QUADTAP = 0x14f;
    internal const ushort ABS_X = 0x00, ABS_Y = 0x01, ABS_MT_SLOT = 0x2f, ABS_MT_POSITION_X = 0x35, ABS_MT_POSITION_Y = 0x36,
        ABS_MT_TRACKING_ID = 0x39;
    private const int INPUT_PROP_POINTER = 0, INPUT_PROP_BUTTONPAD = 2;

    // The pad: 100 × 66 mm at 30 units per mm. libinput needs the resolution to measure how far the fingers went.
    internal const int Width = 3000, Height = 2000, Resolution = 30, Slots = 5;
    internal const int Steps = 24, StepMs = 12, Spacing = 300; // a swipe takes about 0.3 s; fingers 10 mm apart
    private const int Travel = 1200; // 40 mm: far past what libinput and the desktops need to take it as a swipe

    /// <summary>
    /// The events of a gesture the phone names (<c>swipe3up</c>, <c>swipe4left</c>, <c>spread</c>, <c>pinch</c>), or null for
    /// any other name. Fingers move as the phone's did: "up" moves them up the pad. Spread and pinch use four fingers.
    /// </summary>
    internal static Plan? Gesture(string type, int firstTrackingId = 1)
    {
        var m = TrackpadHandler.GestureName.Match(type);
        if (!m.Success) return null;
        Func<double, (int X, int Y)[]> at; // where the fingers are, from 0 (down) to 1 (end of the gesture)
        int n;
        if (m.Groups["pinch"].Success)
        {
            n = 4;
            var spread = m.Groups["pinch"].Value == "spread";
            at = t =>
            {
                var radius = spread ? 300 + 600 * t : 900 - 600 * t;
                return Enumerable.Range(0, n).Select(i =>
                {
                    var angle = Math.PI / 4 + i * Math.PI / 2;
                    return ((int)Math.Round(Width / 2 + radius * Math.Cos(angle)), (int)Math.Round(Height / 2 + radius * Math.Sin(angle)));
                }).ToArray();
            };
        }
        else
        {
            n = m.Groups["n"].Value == "3" ? 3 : 4;
            var (dx, dy) = m.Groups["dir"].Value switch { "up" => (0, -1), "down" => (0, 1), "left" => (-1, 0), _ => (1, 0) };
            at = t => Enumerable.Range(0, n).Select(i =>
            {
                var row = (int)Math.Round((i - (n - 1) / 2.0) * Spacing); // side by side, as fingers lie on a pad
                var shift = (int)Math.Round((t - 0.5) * Travel);
                return (Width / 2 + row + dx * shift, Height / 2 + dy * shift);
            }).ToArray();
        }

        var frames = new List<Frame>();
        for (var step = 0; step <= Steps; step++)
        {
            var points = at(step / (double)Steps);
            var events = new List<Input>();
            for (var i = 0; i < n; i++)
            {
                events.Add(new(EV_ABS, ABS_MT_SLOT, i));
                if (step == 0) events.Add(new(EV_ABS, ABS_MT_TRACKING_ID, firstTrackingId + i));
                events.Add(new(EV_ABS, ABS_MT_POSITION_X, points[i].X));
                events.Add(new(EV_ABS, ABS_MT_POSITION_Y, points[i].Y));
            }
            if (step == 0)
            {
                events.Add(new(EV_KEY, BTN_TOUCH, 1));
                events.Add(new(EV_KEY, Tool(n), 1));
            }
            events.Add(new(EV_ABS, ABS_X, points[0].X)); // the single-touch position follows the first finger
            events.Add(new(EV_ABS, ABS_Y, points[0].Y));
            events.Add(new(EV_SYN, SYN_REPORT, 0));
            frames.Add(new([.. events], step == 0 ? 30 : StepMs));
        }
        return new Plan(n, [.. frames], Lift(n));
    }

    /// <summary>Every finger off the pad.</summary>
    internal static Input[] Lift(int fingers)
    {
        var events = new List<Input>();
        for (var i = 0; i < fingers; i++)
        {
            events.Add(new(EV_ABS, ABS_MT_SLOT, i));
            events.Add(new(EV_ABS, ABS_MT_TRACKING_ID, -1));
        }
        events.Add(new(EV_KEY, BTN_TOUCH, 0));
        events.Add(new(EV_KEY, Tool(fingers), 0));
        events.Add(new(EV_SYN, SYN_REPORT, 0));
        return [.. events];
    }

    /// <summary>How the kernel says how many fingers touch.</summary>
    internal static ushort Tool(int fingers) => fingers switch
    {
        1 => BTN_TOOL_FINGER, 2 => BTN_TOOL_DOUBLETAP, 3 => BTN_TOOL_TRIPLETAP, 4 => BTN_TOOL_QUADTAP, _ => BTN_TOOL_QUINTTAP,
    };

    /// <summary>
    /// Plays a gesture through <paramref name="write"/> (false: the device is gone), pausing between frames, and stops early when
    /// <paramref name="stop"/> says so. Whatever happens, once a frame was written the fingers are lifted again, so the desktop
    /// is never left with fingers down. True when the whole gesture was played.
    /// </summary>
    internal static bool Play(Plan plan, Func<Input[], bool> write, Action<int> pause, Func<bool> stop) =>
        Play(plan, write, pause, stop, out _);

    /// <param name="liftFailed">True when fingers went down and lifting them failed: the caller removes the device, which
    /// releases every contact.</param>
    internal static bool Play(Plan plan, Func<Input[], bool> write, Action<int> pause, Func<bool> stop, out bool liftFailed)
    {
        var touched = false;
        liftFailed = false;
        try
        {
            foreach (var frame in plan.Frames)
            {
                if (stop() || !write(frame.Events)) return false;
                touched = true;
                if (frame.PauseMs > 0) pause(frame.PauseMs);
            }
            return true;
        }
        finally
        {
            if (touched)
                try { liftFailed = !write(plan.Lift); }
                catch { liftFailed = true; }
        }
    }

    /// <summary>The bytes of <c>struct input_event</c>s: a zero time (the kernel stamps them), type, code and value.</summary>
    internal static byte[] Encode(Input[] events)
    {
        var time = 2 * IntPtr.Size; // struct timeval: two longs
        var size = time + 8;
        var bytes = new byte[events.Length * size];
        for (var i = 0; i < events.Length; i++)
        {
            var at = i * size + time;
            BitConverter.TryWriteBytes(bytes.AsSpan(at), events[i].Type);
            BitConverter.TryWriteBytes(bytes.AsSpan(at + 2), events[i].Code);
            BitConverter.TryWriteBytes(bytes.AsSpan(at + 4), events[i].Value);
        }
        return bytes;
    }

    internal const string NoAccess =
        "Trackpad gestures are ignored: they need write access to /dev/uinput, as ydotool has (see docs/SETUP.md)";

    private static readonly object Gate = new();
    private static int _fd = -1;
    private static long _createdAt, _lastUsedAt, _lastRequestAt, _checkedAt, _failedAt;
    private static bool _canOpen, _reported;
    private static string _failure = NoAccess;
    private static int _nextTrackingId = 1, _session, _queued, _creating;
    private static volatile bool _stopping;
    private static Timer? _idle;
    private const int ReadyMs = 500, IdleMs = 60_000, RetryMs = 30_000, MaxQueued = 2;

    /// <summary>
    /// Whether gestures work here, so the phone vibrates for one: the device is there, or <c>/dev/uinput</c> opens for writing
    /// (checked at most every 10 s) and making the device has not just failed.
    /// </summary>
    public static bool Available =>
        OperatingSystem.IsLinux() && (Volatile.Read(ref _fd) >= 0 || (Volatile.Read(ref _failedAt) == 0 && CanOpen()));

    private static bool CanOpen()
    {
        var now = Environment.TickCount64;
        if (_checkedAt == 0 || now - _checkedAt >= 10_000)
        {
            var fd = Open();
            if (fd >= 0) close(fd);
            _canOpen = fd >= 0;
            _checkedAt = now;
        }
        return _canOpen;
    }

    private static bool RetryLater(long now)
    {
        var failed = Volatile.Read(ref _failedAt);
        return failed != 0 && now - failed < RetryMs;
    }

    /// <summary>
    /// Any Trackpad input: makes the device ahead of a gesture (libinput takes a moment to see it) and keeps it.
    /// <paramref name="byRequest"/>: it came by HTTP request (USB, or Wi-Fi without its socket), which no socket close covers.
    /// </summary>
    public static void Touch(bool byRequest)
    {
        if (!OperatingSystem.IsLinux()) return;
        var now = Environment.TickCount64;
        Volatile.Write(ref _lastUsedAt, now);
        if (byRequest) Volatile.Write(ref _lastRequestAt, now);
        // one attempt at a time, and after a failure none for a while: not one per message
        if (Volatile.Read(ref _fd) >= 0 || RetryLater(now) || !CanOpen() || Interlocked.Exchange(ref _creating, 1) == 1) return;
        var session = Volatile.Read(ref _session);
        Task.Run(() =>
        {
            try { lock (Gate) if (session == _session && !_stopping) Create(out _); }
            catch { }
            finally { Volatile.Write(ref _creating, 0); }
        });
    }

    /// <summary>Plays the gesture the phone sent; false for a name that is no gesture.</summary>
    public static bool Run(string type, Action<Exception>? onFailure)
    {
        if (!OperatingSystem.IsLinux() || Gesture(type) is null) return false;
        Volatile.Write(ref _lastUsedAt, Environment.TickCount64);
        // the phone sends one gesture per touch; at most one plays and one waits, so no client can pile up work here
        if (Interlocked.Increment(ref _queued) > MaxQueued)
        {
            Interlocked.Decrement(ref _queued);
            return true;
        }
        var session = Volatile.Read(ref _session);
        Task.Run(() =>
        {
            try
            {
                lock (Gate)
                {
                    // sent before the Trackpad closed (or the phone lost its permission, which closes it): dropped
                    if (session != _session || _stopping) return;
                    if (!Create(out var why))
                    {
                        if (!_reported) { _reported = true; onFailure?.Invoke(new LinuxGesturesUnavailable(why)); }
                        return;
                    }
                    var wait = ReadyMs - (Environment.TickCount64 - _createdAt);
                    if (wait > 0) Thread.Sleep((int)wait);
                    var plan = Gesture(type, _nextTrackingId)!;
                    _nextTrackingId = _nextTrackingId > 60_000 ? 1 : _nextTrackingId + plan.Fingers;
                    var fd = _fd;
                    Play(plan, events => Write(fd, events), Thread.Sleep, () => _stopping || session != Volatile.Read(ref _session), out var liftFailed);
                    if (liftFailed) Destroy(); // removing the device releases every contact the lift could not
                }
            }
            catch (Exception ex) { onFailure?.Invoke(ex); }
            finally { Interlocked.Decrement(ref _queued); }
        });
        return true;
    }

    /// <summary>
    /// The last Trackpad socket closed: gestures still waiting are dropped, one under way lifts its fingers, and the device goes.
    /// A phone that used the Trackpad by HTTP request lately (USB) has no socket to close: then the idle timer removes it.
    /// </summary>
    public static void SessionClosed()
    {
        if (!OperatingSystem.IsLinux() || Environment.TickCount64 - Volatile.Read(ref _lastRequestAt) < IdleMs) return;
        Interlocked.Increment(ref _session);
        lock (Gate) Destroy();
    }

    /// <summary>The agent stops: nothing plays any more, a gesture under way lifts its fingers, and the device goes.</summary>
    public static void Stop()
    {
        if (!OperatingSystem.IsLinux()) return;
        _stopping = true;
        Interlocked.Increment(ref _session);
        lock (Gate) Destroy();
    }

    private static bool Create(out string why)
    {
        why = _failure;
        if (_fd >= 0) return true;
        if (RetryLater(Environment.TickCount64)) return false;
        var fd = Open();
        if (fd < 0) { why = NoAccess; return false; }
        try
        {
            Set(fd, UI_SET_EVBIT, EV_SYN);
            Set(fd, UI_SET_EVBIT, EV_KEY);
            Set(fd, UI_SET_EVBIT, EV_ABS);
            foreach (var key in new[] { BTN_LEFT, BTN_TOUCH, BTN_TOOL_FINGER, BTN_TOOL_DOUBLETAP, BTN_TOOL_TRIPLETAP, BTN_TOOL_QUADTAP, BTN_TOOL_QUINTTAP })
                Set(fd, UI_SET_KEYBIT, key);
            Set(fd, UI_SET_PROPBIT, INPUT_PROP_POINTER);
            Set(fd, UI_SET_PROPBIT, INPUT_PROP_BUTTONPAD); // a clickpad, as most laptops have: libinput then counts it a touchpad
            foreach (var (code, max, resolution) in new (ushort, int, int)[]
                     {
                         (ABS_X, Width, Resolution), (ABS_Y, Height, Resolution), (ABS_MT_SLOT, Slots - 1, 0),
                         (ABS_MT_TRACKING_ID, 65535, 0), (ABS_MT_POSITION_X, Width, Resolution), (ABS_MT_POSITION_Y, Height, Resolution),
                     })
            {
                Set(fd, UI_SET_ABSBIT, code);
                var abs = new UinputAbsSetup { Code = code, Maximum = max, Resolution = resolution };
                if (ioctl(fd, UI_ABS_SETUP, ref abs) < 0) throw Failed("UI_ABS_SETUP");
            }
            var setup = new UinputSetup { BusType = 0x18 /* BUS_I2C, as a laptop's touchpad */, Vendor = 0x1209, Product = 0x7070, Version = 1, Name = "PhoneBox Trackpad" };
            if (ioctl(fd, UI_DEV_SETUP, ref setup) < 0) throw Failed("UI_DEV_SETUP");
            if (ioctl(fd, UI_DEV_CREATE, 0) < 0) throw Failed("UI_DEV_CREATE");
        }
        catch (Exception ex)
        {
            close(fd);
            // gestures count as unavailable until a later try (after RetryMs) works
            why = _failure = "Trackpad gestures are ignored: the virtual touchpad could not be made (" + ex.Message + ")";
            Volatile.Write(ref _failedAt, Math.Max(1, Environment.TickCount64));
            return false;
        }
        Volatile.Write(ref _failedAt, 0);
        _fd = fd;
        _createdAt = Environment.TickCount64;
        _idle = new Timer(_ => CloseWhenIdle(), null, 15_000, 15_000);
        return true;
    }

    /// <summary>Idle for a minute: decided under the lock, so input that came meanwhile (and a gesture playing) keeps it.</summary>
    private static void CloseWhenIdle()
    {
        lock (Gate)
            if (Environment.TickCount64 - Volatile.Read(ref _lastUsedAt) >= IdleMs) Destroy();
    }

    private static void Destroy()
    {
        if (_fd < 0) return;
        _idle?.Dispose();
        _idle = null;
        ioctl(_fd, UI_DEV_DESTROY, 0);
        close(_fd);
        _fd = -1;
    }

    private static bool Write(int fd, Input[] events)
    {
        var bytes = Encode(events);
        return fd >= 0 && write(fd, bytes, (nuint)bytes.Length) == bytes.Length;
    }

    private static int Open() => open("/dev/uinput", O_WRONLY | O_NONBLOCK | O_CLOEXEC);

    private static void Set(int fd, nuint request, int value)
    {
        if (ioctl(fd, request, value) < 0) throw Failed("ioctl " + request.ToString("x"));
    }

    private static Exception Failed(string what) => new IOException(what + " failed, errno " + Marshal.GetLastPInvokeError());

    // linux/uinput.h: _IO('U', n) and _IOW('U', n, size)
    internal static nuint Iow(int nr, int size) => (nuint)((1u << 30) | ((uint)size << 16) | ('U' << 8) | (uint)nr);
    private static readonly nuint UI_DEV_CREATE = 0x5501, UI_DEV_DESTROY = 0x5502;
    internal static readonly nuint UI_DEV_SETUP = Iow(3, Marshal.SizeOf<UinputSetup>()), UI_ABS_SETUP = Iow(4, Marshal.SizeOf<UinputAbsSetup>()),
        UI_SET_EVBIT = Iow(100, sizeof(int)), UI_SET_KEYBIT = Iow(101, sizeof(int)), UI_SET_ABSBIT = Iow(103, sizeof(int)), UI_SET_PROPBIT = Iow(110, sizeof(int));
    private const int O_WRONLY = 1, O_NONBLOCK = 0x800, O_CLOEXEC = 0x80000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    internal struct UinputSetup
    {
        public ushort BusType, Vendor, Product, Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Name;
        public uint FfEffectsMax;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UinputAbsSetup
    {
        public ushort Code;
        public int Value, Minimum, Maximum, Fuzz, Flat, Resolution;
    }

    [DllImport("libc", SetLastError = true)] private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int close(int fd);
    [DllImport("libc", SetLastError = true)] private static extern nint write(int fd, byte[] data, nuint length);
    [DllImport("libc", SetLastError = true)] private static extern int ioctl(int fd, nuint request, int value);
    [DllImport("libc", SetLastError = true)] private static extern int ioctl(int fd, nuint request, ref UinputSetup setup);
    [DllImport("libc", SetLastError = true)] private static extern int ioctl(int fd, nuint request, ref UinputAbsSetup setup);
}
