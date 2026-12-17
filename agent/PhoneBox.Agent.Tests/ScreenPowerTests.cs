using PhoneBox.Agent;
using Xunit;

/// <summary>builtin:screens with one, two, three and more monitors, with and without DDC/CI.</summary>
public sealed class ScreenPowerTests
{
    private sealed class Native(params bool[] ddc) : IScreenNative
    {
        public readonly List<string> Calls = [];
        // 1-based monitors that refuse the next "on" writes
        public readonly HashSet<int> StayDark = [];
        public IReadOnlyList<(string Device, bool Ddc)> Power(bool on)
        {
            lock (Calls)
            {
                Calls.Add(on ? "power on" : "power off");
                return ddc.Select((ok, i) => ($@"\\.\DISPLAY{i + 1}", ok && !(on && StayDark.Contains(i + 1)))).ToArray();
            }
        }
        public void Cover(IReadOnlyList<string> devices) { lock (Calls) Calls.Add("cover " + string.Join(",", devices.Select(d => d[^1]))); }
        public void Uncover() { lock (Calls) Calls.Add("uncover"); }
        public void DisplayOff() { lock (Calls) Calls.Add("display off"); }
        public void DisplayOn() { lock (Calls) Calls.Add("display on"); }
        public string[] Seen() { lock (Calls) return [.. Calls]; }
    }

    // the user never touches the computer unless a test says so
    private static ScreenPower Screens(Native native, Func<double>? idle = null) =>
        new(native, idle ?? (() => 3600), TimeSpan.FromMilliseconds(10));

    [Theory]
    [InlineData(new[] { true })]
    [InlineData(new[] { true, true })]
    [InlineData(new[] { true, true, true })]
    [InlineData(new[] { true, true, true, true, true })]
    public void MonitorsWithDdcAreSwitchedAtTheMonitorOnly(bool[] ddc)
    {
        var native = new Native(ddc);
        var screens = Screens(native);

        screens.Toggle();
        Assert.True(screens.Off);
        screens.Toggle();

        Assert.False(screens.Off);
        Assert.Equal(["power off", "power on"], native.Seen());
    }

    [Theory]
    [InlineData(new[] { true, false }, "cover 2")]
    [InlineData(new[] { false, true, true }, "cover 1")]
    [InlineData(new[] { true, false, false }, "cover 2,3")]
    [InlineData(new[] { false, true, false, true }, "cover 1,3")]
    public void MonitorsWithoutDdcAreCoveredWhenAnotherTookIt(bool[] ddc, string cover)
    {
        var native = new Native(ddc);
        var screens = Screens(native);

        screens.Toggle();
        screens.Toggle();

        Assert.Equal(["power off", cover, "power on", "uncover"], native.Seen());
    }

    [Theory]
    [InlineData(new bool[0])]
    [InlineData(new[] { false })]
    [InlineData(new[] { false, false })]
    [InlineData(new[] { false, false, false })]
    public void WithoutAnyDdcWindowsTurnsTheDisplaysOff(bool[] ddc)
    {
        var native = new Native(ddc);
        var screens = Screens(native);

        screens.Toggle();
        screens.Toggle();

        Assert.Equal(["power off", "display off", "power on", "display on"], native.Seen());
    }

    [Fact]
    public async Task InputOnTheComputerTurnsThemBackOn()
    {
        var native = new Native(true, false);
        var idle = 3600.0;
        var screens = Screens(native, () => Volatile.Read(ref idle));

        screens.Toggle();
        await Task.Delay(1300);
        Volatile.Write(ref idle, 0);
        await Until(() => !screens.Off);

        Assert.Equal(["power off", "cover 2", "power on", "uncover"], native.Seen());
    }

    [Fact]
    public async Task InputRightAfterTheKeyIsNotTheUserComingBack()
    {
        var native = new Native(true);
        var screens = Screens(native, () => 0);

        screens.Toggle();
        await Task.Delay(500);

        Assert.True(screens.Off);
    }

    [Fact]
    public async Task WindowsWokeTheDisplaysItselfSoTheyAreNotWokenAgain()
    {
        var native = new Native(false, false);
        var idle = 3600.0;
        var screens = Screens(native, () => Volatile.Read(ref idle));

        screens.Toggle();
        await Task.Delay(1300);
        Volatile.Write(ref idle, 0);
        await Until(() => !screens.Off);

        Assert.Equal(["power off", "display off", "power on"], native.Seen());
    }

    [Fact]
    public async Task AfterTheKeyTurnsThemOnInputChangesNothing()
    {
        var native = new Native(true);
        var idle = 3600.0;
        var screens = Screens(native, () => Volatile.Read(ref idle));

        screens.Toggle();
        screens.Toggle();
        Volatile.Write(ref idle, 0);
        await Task.Delay(1300);

        Assert.False(screens.Off);
        Assert.Equal(["power off", "power on"], native.Seen());
    }

    [Fact]
    public void AMonitorThatDoesNotWakeKeepsTheScreensOffForTheNextTap()
    {
        var native = new Native(true, true, false);
        var screens = Screens(native);
        screens.Toggle();
        native.StayDark.Add(2);

        var error = Assert.Throws<InvalidOperationException>(screens.Toggle).Message;
        Assert.Contains("DISPLAY2", error);
        Assert.DoesNotContain("DISPLAY3", error); // never switched by DDC/CI, so not expected to answer
        Assert.True(screens.Off);

        native.StayDark.Clear();
        screens.Toggle();
        Assert.False(screens.Off);
        Assert.Equal(["power off", "cover 3", "power on", "uncover", "power on"], native.Seen());
    }

    [Fact]
    public async Task AMonitorThatDoesNotWakeOnInputIsTriedAgainAtTheNextInput()
    {
        var native = new Native(true);
        var idle = 3600.0;
        var screens = Screens(native, () => Volatile.Read(ref idle));
        screens.Toggle();
        native.StayDark.Add(1);
        await Task.Delay(1300);
        Volatile.Write(ref idle, 0);
        await Until(() => native.Seen().Length == 2);
        Assert.True(screens.Off);

        native.StayDark.Clear();
        Volatile.Write(ref idle, 3600);
        await Task.Delay(1300);
        Volatile.Write(ref idle, 0);
        await Until(() => !screens.Off);
        Assert.Equal(["power off", "power on", "power on"], native.Seen());
    }

    [Fact]
    public async Task TheGracePeriodCountsFromTheTapNotFromTheEndOfTheSlowWrites()
    {
        var tap = System.Diagnostics.Stopwatch.StartNew();
        // the user comes back 1.2 s after the tap, while the writes take 1.5 s
        double Idle() => tap.Elapsed.TotalSeconds > 1.2 ? tap.Elapsed.TotalSeconds - 1.2 : 3600;
        var screens = new ScreenPower(new SlowNative(TimeSpan.FromMilliseconds(1500)), Idle, TimeSpan.FromMilliseconds(10));

        screens.Toggle();
        await Until(() => !screens.Off);
    }

    private sealed class SlowNative(TimeSpan delay) : IScreenNative
    {
        public IReadOnlyList<(string Device, bool Ddc)> Power(bool on)
        {
            if (!on) Thread.Sleep(delay);
            return [(@"\\.\DISPLAY1", true)];
        }
        public void Cover(IReadOnlyList<string> devices) { }
        public void Uncover() { }
        public void DisplayOff() { }
        public void DisplayOn() { }
    }

    [Fact]
    public void SavingDropsAStateKeyOrOffActionLeftFromAnotherCommand()
    {
        var dir = Directory.CreateTempSubdirectory("pb-screens-").FullName;
        try
        {
            var store = new ConfigStore(Path.Combine(dir, "config.json"));
            Assert.Null(store.Save("""{ "shortcuts": [ { "id": "s", "label": "Screens", "cmd": "builtin:screens", "toggle": true, "stateKey": "lamp", "offCmd": "notepad.exe", "offArgs": "x" } ] }"""));
            var key = store.Get().Shortcuts.Single();
            Assert.Null(key.StateKey);
            Assert.Null(key.OffCmd);
            Assert.Null(key.OffArgs);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ElsewhereTheKeySaysSo()
    {
        var screens = new ScreenPower(null);
        Assert.False(screens.Supported);
        Assert.Contains("Windows", Assert.Throws<InvalidOperationException>(screens.Toggle).Message);
    }

    [Fact]
    public void TheKeyIsAnOnOffKeyLitWhileTheScreensAreOn()
    {
        var before = Shortcuts.Screens;
        try
        {
            var screens = Shortcuts.Screens = Screens(new Native(true));
            var key = new Shortcut { Id = "screens", Label = "Screens", Cmd = "builtin:screens" };
            Assert.True(Shortcuts.State(key, null, null));
            screens.Toggle();
            Assert.False(Shortcuts.State(key, null, null));
            screens.Toggle();

            Shortcuts.Screens = new ScreenPower(null);
            Assert.Null(Shortcuts.State(key, null, null));
        }
        finally { Shortcuts.Screens = before; }
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }
}
