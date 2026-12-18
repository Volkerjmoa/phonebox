using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// The script that finds the computer again when it starts with the phone plugged in (#1825): when the agent starts and
/// stops it, against a fake adb (never the real one or a phone), and what the script does, with a simulated phone.
/// </summary>
[Collection("adb session")] // SessionEndingTests flips the static session-ending window
public sealed class AdbUsbReconnectTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "phonebox-usb-reconnect-" + Guid.NewGuid().ToString("N"));

    public AdbUsbReconnectTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string ConfigPath => Path.Combine(_dir, "config.json");
    private string CallLog => Path.Combine(_dir, "calls.log");
    private string Running => Path.Combine(_dir, "running.txt");     // what /proc/<pid>/cmdline says; no file: not running
    private string Unplugged => Path.Combine(_dir, "unplugged");
    private string Received => Path.Combine(_dir, "received.txt");   // the script as it came in on standard input
    private string Refused => Path.Combine(_dir, "refused");         // the phone refuses the script (adb exits with 1)

    private string FakeAdb(string serial = "FAKE1", int sdk = 34)
    {
        if (OperatingSystem.IsWindows())
        {
            var cmd = Path.Combine(_dir, "adb.cmd");
            File.WriteAllText(cmd, string.Join("\r\n",
                "@echo off",
                ">>\"%~dp0calls.log\" echo %*",
                "if \"%1\"==\"devices\" if exist \"%~dp0unplugged\" (echo List of devices attached& exit /b 0)",
                $"if \"%1\"==\"devices\" (echo List of devices attached& echo {serial}\tdevice& exit /b 0)",
                "set \"a=%~4\"",
                $"if \"%~4\"==\"getprop\" (echo {sdk}& exit /b 0)",
                "if \"%~4\"==\"pm\" (echo package:/data/app/base.apk& exit /b 0)",
                "if \"%a:~0,5%\"==\"cat /\" goto running",
                "if \"%a:~0,5%\"==\"cat >\" goto receive",
                "exit /b 0",
                ":running",
                "if exist \"%~dp0running.txt\" type \"%~dp0running.txt\"",
                "exit /b 0",
                ":receive",
                "if exist \"%~dp0refused\" exit /b 1",
                "findstr \"^\" > \"%~dp0received.txt\"",
                "exit /b 0", ""));
            return cmd;
        }
        var sh = Path.Combine(_dir, "adb");
        File.WriteAllText(sh, string.Join("\n",
            "#!/bin/sh",
            "dir=$(dirname \"$0\")",
            "echo \"$*\" >> \"$dir/calls.log\"",
            "if [ \"$1\" = devices ] && [ -f \"$dir/unplugged\" ]; then echo 'List of devices attached'; exit 0; fi",
            $"if [ \"$1\" = devices ]; then printf 'List of devices attached\\n{serial}\\tdevice\\n'; exit 0; fi",
            "case \"$4\" in",
            $"  getprop) echo {sdk} ;;",
            "  pm) echo package:/data/app/base.apk ;;",
            "  'cat /'*) if [ -f \"$dir/running.txt\" ]; then cat \"$dir/running.txt\"; fi ;;",
            "  'cat >'*) if [ -f \"$dir/refused\" ]; then exit 1; fi; cat > \"$dir/received.txt\" ;;",
            "esac",
            "exit 0", ""));
        File.SetUnixFileMode(sh, (UnixFileMode)0b111_101_101);
        return sh;
    }

    private ConfigStore Store(string fake, bool on, string? deviceSerial = null)
    {
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(new
        {
            adbPath = fake, deviceSerial, usb = new { reconnect = on },
            display = new { homeScreen = false, keepAwake = false, openOnConnect = false, followComputerLock = false },
        }));
        var store = new ConfigStore(ConfigPath);
        Assert.Equal(fake, AdbReverse.FindAdb(store.Get().AdbPath)); // never reach the real adb
        return store;
    }

    private static Task Round(AdbReverse adb) => (Task)typeof(AdbReverse)
        .GetMethod("Ensure", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(adb, [CancellationToken.None])!;

    private string[] Calls(string part) => File.Exists(CallLog) ? File.ReadAllLines(CallLog).Where(l => l.Contains(part, StringComparison.Ordinal)).ToArray() : [];
    private int Asked => Calls("/cmdline").Count(l => !l.Contains("kill", StringComparison.Ordinal));
    private int Started => Calls("setsid nohup sh").Length;
    private int Stopped => Calls("kill").Length;

    [Fact]
    public async Task ThePhoneGetsTheScriptOnceForEachConnection()
    {
        using var adb = new AdbReverse(Store(FakeAdb(), on: true), NullLogger<AdbReverse>.Instance);
        await Round(adb);
        await Round(adb);
        Assert.Equal((1, 1), (Asked, Started));
        Assert.Equal(AdbReverse.UsbScriptText.TrimEnd('\n').Split('\n'), File.ReadAllLines(Received));
        Assert.Contains(AdbReverse.UsbScriptVersion, Calls("setsid")[0]);

        File.WriteAllText(Unplugged, "");
        await Round(adb);
        File.Delete(Unplugged);
        await Round(adb); // back, after a restart of the phone: the script is gone
        Assert.Equal((2, 2), (Asked, Started));
        Assert.Equal(0, Stopped);
    }

    [Fact]
    public async Task AScriptThatStillRunsIsLeftAloneAndAnOlderOneIsReplaced()
    {
        var fake = FakeAdb();
        File.WriteAllText(Running, $"sh\0/data/local/tmp/phonebox-usb.sh\0{AdbReverse.UsbScriptVersion}\0");
        using (var adb = new AdbReverse(Store(fake, on: true), NullLogger<AdbReverse>.Instance)) await Round(adb);
        Assert.Equal((1, 0), (Asked, Started));

        File.WriteAllText(Running, "sh\0/data/local/tmp/phonebox-usb.sh\0000000000000\0");
        using (var adb = new AdbReverse(Store(fake, on: true), NullLogger<AdbReverse>.Instance)) await Round(adb);
        Assert.Equal(1, Started);
    }

    [Fact]
    public async Task AFailedStartIsTriedAgainAFewTimesThenAtTheNextConnection()
    {
        File.WriteAllText(Refused, "");
        using var adb = new AdbReverse(Store(FakeAdb(), on: true), NullLogger<AdbReverse>.Instance);
        for (var i = 0; i < AdbReverse.UsbScriptTries + 2; i++) await Round(adb);
        Assert.Equal(AdbReverse.UsbScriptTries, Started); // each try reached the phone, then the agent waits

        File.Delete(Refused);
        File.WriteAllText(Unplugged, "");
        await Round(adb);
        File.Delete(Unplugged);
        await Round(adb); // plugged in again: tried at once, and it works
        await Round(adb);
        Assert.Equal(AdbReverse.UsbScriptTries + 1, Started);
    }

    [Fact]
    public async Task ThePhoneGetsNoScriptWhileTheAgentCannotNoteIt()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "usb-reconnect.json")); // a folder in its place: it cannot be written
        using var adb = new AdbReverse(Store(FakeAdb(), on: true), NullLogger<AdbReverse>.Instance);
        for (var i = 0; i < AdbReverse.UsbScriptTries + 1; i++) await Round(adb);
        Assert.Equal((AdbReverse.UsbScriptTries, 0), (Asked, Started)); // turning it off later could not find it
    }

    [Theory]
    [InlineData("FAKE1", 27)]                // Android 8.1: no port names the script can read
    [InlineData("192.168.1.20:41000", 34)]   // Wi-Fi ADB has no cable
    public async Task APhoneItCannotHelpIsLeftAlone(string serial, int sdk)
    {
        using var adb = new AdbReverse(Store(FakeAdb(serial, sdk), on: true, deviceSerial: serial), NullLogger<AdbReverse>.Instance);
        await Round(adb);
        Assert.Contains(Calls("reverse"), l => l.Contains(serial, StringComparison.Ordinal)); // the phone itself was set up
        Assert.Equal((0, 0), (Asked, Started));
    }

    [Fact]
    public async Task TurningItOffStopsTheScriptEvenAfterARestartOfTheAgent()
    {
        var fake = FakeAdb();
        using (var never = new AdbReverse(Store(fake, on: false), NullLogger<AdbReverse>.Instance)) await Round(never);
        Assert.Equal((0, 0, 0), (Asked, Started, Stopped)); // off and never on: the phone is not even asked

        using (var on = new AdbReverse(Store(fake, on: true), NullLogger<AdbReverse>.Instance)) await Round(on);
        Assert.Equal(1, Started);

        using var off = new AdbReverse(Store(fake, on: false), NullLogger<AdbReverse>.Instance);
        File.WriteAllText(Unplugged, "");
        await Round(off);
        Assert.Equal(0, Stopped);
        File.Delete(Unplugged);
        await Round(off); // it was away when the setting changed
        await Round(off);
        Assert.Equal((1, 1), (Started, Stopped));
    }

    [Fact]
    public void ItIsOptInAndStaysOnTheComputer()
    {
        Assert.False(new AgentConfig().Usb.Reconnect);
        foreach (var name in new[] { "config.default.json", "config.default.macos.json", "config.default.linux.json" })
        {
            using var stream = AppPaths.Resource(name)!;
            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            Assert.False(doc.RootElement.GetProperty("usb").GetProperty("reconnect").GetBoolean());
        }
        foreach (var (value, on) in new[] { ("true", true), ("false", false), ("null", false), ("\"yes\"", false), ("1", false) })
        {
            File.WriteAllText(ConfigPath, $"{{ \"usb\": {{ \"reconnect\": {value} }} }}");
            Assert.Equal(on, new ConfigStore(ConfigPath).Get().Usb.Reconnect);
        }
        File.WriteAllText(ConfigPath, "{ \"usb\": null }");
        Assert.False(new ConfigStore(ConfigPath).Get().Usb.Reconnect);
        using var shared = JsonDocument.Parse(JsonSerializer.Serialize(new AgentConfig { Usb = new() { Reconnect = true } }.ToPublic()));
        Assert.False(shared.RootElement.TryGetProperty("usb", out _));
    }

    // ---- the script itself, with a phone that only exists as shell functions

    /// <summary>
    /// A phone and its cable, on a clock that only "sleep" moves. ON: the port gets power. HOST: the computer answers from
    /// then on. GONE: it stops answering. OFF: the port loses power. WALL: a wall charger. LAPTOP: the other side takes the
    /// role. ASLEEP: the phone was on a computer until then, and sleeps from then until just after ON. END: the test is over.
    /// </summary>
    private const string Phone = """
        T=0; AT=$ON; LEFT=-1; ROLE=sink; HELD=0
        echo "0.00 0" > "$PHONEBOX_UPTIME"
        plug() {
          if [ $T -lt $ASLEEP ]; then echo usb
          elif [ $T -lt $ON ] || [ $T -ge $OFF ] || [ $T -lt $LEFT ] || [ $ROLE = source ]; then echo none
          elif [ $WALL = 1 ]; then echo ac
          elif [ $T -lt $((AT + 5)) ]; then echo usb
          elif [ $HOST -le $((AT + 5)) ] && [ $GONE -gt $T ]; then echo usb
          else echo ac; fi
        }
        dumpsys() {
          case "$1 $2" in
            "battery ") case $(plug) in usb) echo "  USB powered: true" ;; ac) echo "  AC powered: true" ;; esac ;;
            "usb set-port-roles")
              echo "role $4" >> "$PHONEBOX_DIR/calls"
              if [ "$4" = sink ]; then ROLE=sink; LEFT=$T; AT=$T
              elif [ $LAPTOP = 1 ]; then ROLE=source
              else LEFT=$((T + 9)); AT=$LEFT; fi ;;
            "usb ") if [ $PORT = 1 ]; then printf 'port_manager={\n    usb_ports={\n        id=port0\n        power_role=%s\n            power_role=source\n' $ROLE; fi ;;
          esac
        }
        am() {
          case "$*" in
            *"USB_RECONNECT_WAKE -n net.oxog.phonebox.deskpanel/.UsbWakeReceiver --ez hold true") HELD=1 ;;
            *"USB_RECONNECT_WAKE -n net.oxog.phonebox.deskpanel/.UsbWakeReceiver --ez hold false") HELD=0 ;;
            *) HELD=wrong ;;
          esac
          echo "held $HELD at $T" >> "$PHONEBOX_DIR/calls"
        }
        sleep() {
          T=$((T + $1))
          if [ $ASLEEP -gt 0 ] && [ $T -ge $ASLEEP ] && [ $T -lt $ON ]; then T=$((ON + 2)); fi
          echo "$T.00 0" > "$PHONEBOX_UPTIME"
          if [ $T -gt $END ]; then exit 0; fi
        }
        """;

    private static string? Shell => OperatingSystem.IsWindows()
        ? new[] { @"C:\Program Files\Git\bin\sh.exe", @"C:\Program Files\Git\usr\bin\sh.exe" }.FirstOrDefault(File.Exists)
        : "/bin/sh";

    [Theory]
    [InlineData("ON=10 HOST=27", 1, "computer found after 1 replug(s)")]   // the computer answers 17 s after the port gets power
    [InlineData("ON=11 HOST=81", 4, "computer found after 4 replug(s)")]   // a slow one
    [InlineData("ON=100 HOST=117 ASLEEP=20 END=160", 1, "computer found after 1 replug(s)")] // the phone slept while it was off
    [InlineData("ON=10 HOST=10", 0, null)]                                 // a computer that is already on
    [InlineData("ON=10 WALL=1", 0, null)]                                   // a wall charger
    [InlineData("ON=0 HOST=0 GONE=40", 0, null)]                            // switched off, but the port keeps its power
    [InlineData("ON=10 END=290", 15, "no computer answered: waiting for the next plug")]
    [InlineData("ON=10 LAPTOP=1", 1, "the other side took the role: giving it back, not trying again")]
    [InlineData("ON=10 PORT=0", 0, "no USB-C port that can change its role")]
    public async Task TheScriptReplugsOnlyAPortThatStoppedLookingLikeAComputer(string phone, int replugs, string? says)
    {
        if (Shell is not { } shell) return; // a Windows computer without Git: nothing here runs a shell script
        File.WriteAllText(Path.Combine(_dir, "phone.sh"), Phone.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(_dir, "script.sh"), AdbReverse.UsbScriptText);
        var start = new ProcessStartInfo(shell);
        foreach (var a in new[] { "-c", "cd \"$TEST_DIR\" && . ./phone.sh && . ./script.sh" }) start.ArgumentList.Add(a); // RunAsync sets its own folder
        start.Environment["TEST_DIR"] = _dir.Replace('\\', '/');
        foreach (var pair in ("HOST=9999 GONE=9999 OFF=9999 WALL=0 LAPTOP=0 ASLEEP=0 PORT=1 END=110 PHONEBOX_DIR=. PHONEBOX_UPTIME=./uptime " + phone).Split(' '))
            start.Environment[pair.Split('=')[0]] = pair.Split('=')[1];
        var result = await ToolProcess.RunAsync(start, TimeSpan.FromSeconds(100), CancellationToken.None);
        Assert.Equal((0, ""), (result.ExitCode, result.Error));

        var calls = File.Exists(Path.Combine(_dir, "calls")) ? File.ReadAllLines(Path.Combine(_dir, "calls")) : [];
        var said = File.ReadAllText(Path.Combine(_dir, "phonebox-usb.log"));
        Assert.Equal(replugs, calls.Count(c => c == "role source"));
        if (says is not null) Assert.Contains(says, said);
        Assert.Equal(calls.Contains("role sink"), phone.Contains("LAPTOP")); // a role the other side took is given back
        // the app holds the wake lock: asked in the form its receiver takes, let go at the end, and asked again often
        // enough while held that its one-minute timeout never ends it early
        var held = calls.Where(c => c.StartsWith("held", StringComparison.Ordinal)).Select(c => c.Split(' ')).ToArray();
        Assert.DoesNotContain(held, h => h[1] == "wrong");
        if (held.Length > 0) Assert.Equal("0", held[^1][1]);
        for (var i = 1; i < held.Length; i++)
            if (held[i - 1][1] == "1") Assert.True(int.Parse(held[i][3]) - int.Parse(held[i - 1][3]) < 60, string.Join(' ', held[i]));
    }
}
