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

    private static string Settings(string fake, bool on, string? deviceSerial = null) => JsonSerializer.Serialize(new
    {
        adbPath = fake, deviceSerial, usb = new { reconnect = on },
        display = new { homeScreen = false, keepAwake = false, openOnConnect = false, followComputerLock = false },
    });

    private ConfigStore Store(string fake, bool on, string? deviceSerial = null)
    {
        File.WriteAllText(ConfigPath, Settings(fake, on, deviceSerial));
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
    private string Noted => Path.Combine(_dir, "usb-reconnect.json");
    private string[] NotedPhones => JsonSerializer.Deserialize<string[]>(File.ReadAllText(Noted))!;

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

    [Fact]
    public async Task AScriptAlreadyRunningStaysNotedWhileTheListCannotBeSavedAndTurningItOffStopsIt()
    {
        var fake = FakeAdb();
        File.WriteAllText(Running, $"sh\0/data/local/tmp/phonebox-usb.sh\0{AdbReverse.UsbScriptVersion}\0");
        Directory.CreateDirectory(Noted); // a folder in its place: it cannot be written
        var store = Store(fake, on: true);
        using var adb = new AdbReverse(store, NullLogger<AdbReverse>.Instance);
        await Round(adb);
        await Round(adb); // not saved: asked again
        Assert.Equal((2, 0), (Asked, Started));

        Assert.Null(store.Save(Settings(fake, on: false)));
        await Round(adb);
        Assert.Equal(1, Stopped); // still noted in the agent, so it is stopped
    }

    [Fact]
    public async Task AListThatCannotBeReadIsNotWrittenOver()
    {
        File.WriteAllText(Noted, "[\"OTHER\"]"); // a phone that is away now still has the script
        var fake = FakeAdb();
        using (var locked = new FileStream(Noted, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using var adb = new AdbReverse(Store(fake, on: true), NullLogger<AdbReverse>.Instance);
            await Round(adb);
            if (OperatingSystem.IsWindows()) Assert.Equal(0, Started); // unreadable (elsewhere the lock is only advisory)
            locked.Close();
            await Round(adb);
            Assert.Equal(1, Started);
        }
        Assert.Equal(new[] { "FAKE1", "OTHER" }, NotedPhones.Order());
    }

    [Fact]
    public async Task ASaveThatFailsLeavesTheListAsItWas()
    {
        File.WriteAllText(Noted, "[\"OTHER\"]");
        Directory.CreateDirectory(Noted + ".tmp"); // the new list cannot be written next to it
        using var adb = new AdbReverse(Store(FakeAdb(), on: true), NullLogger<AdbReverse>.Instance);
        await Round(adb);
        Assert.Equal(0, Started);
        Assert.Equal(new[] { "OTHER" }, NotedPhones);

        Directory.Delete(Noted + ".tmp");
        await Round(adb);
        Assert.Equal(1, Started);
        Assert.Equal(new[] { "FAKE1", "OTHER" }, NotedPhones.Order());
        Assert.False(File.Exists(Noted + ".tmp"));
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
        // the files go last, whatever came before: a script this could not reach sees its file gone and ends by itself
        // (TheScriptEndsByItselfWhenItsFileIsGone)
        Assert.EndsWith("; rm -f /data/local/tmp/phonebox-usb.sh /data/local/tmp/phonebox-usb.sh.new /data/local/tmp/phonebox-usb.pid /data/local/tmp/phonebox-usb.log",
            Calls("kill")[0].TrimEnd(' ', '"'));
        Assert.Empty(NotedPhones);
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
    /// role. ASLEEP: the phone was on a computer until then, and sleeps from then until just after ON. APP=0: a PhoneBox app
    /// from before its wake receiver. CMDLOCK=0: an Android without "cmd power set-wakelock". REMOVED: the agent deletes the
    /// script's file then. KILLED: the script is stopped then. END: the test is over.
    /// </summary>
    private const string Phone = """
        T=0; AT=$ON; LEFT=-1; ROLE=sink; HELD=0; CMDN=0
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
          if [ $APP = 1 ] || [ $HELD = wrong ]; then echo "lock app $HELD at $T" >> "$PHONEBOX_DIR/calls"; fi
          echo "Broadcasting: Intent { flg=0x20 }"
          echo "Broadcast completed: result=$APP"
        }
        cmd() {
          case "$CMDLOCK $1 $2 $3" in
            "1 power set-wakelock acquire") CMDN=$((CMDN + 1)); echo "lock cmd 1 at $T" >> "$PHONEBOX_DIR/calls"; echo "WakeLock{1 held=true, refCount=$CMDN}" ;;
            "1 power set-wakelock release") CMDN=$((CMDN - 1)); echo "lock cmd 0 at $T" >> "$PHONEBOX_DIR/calls" ;;
            *) echo "Unknown command: $2" >&2; return 255 ;;
          esac
        }
        sleep() {
          T=$((T + $1))
          if [ $ASLEEP -gt 0 ] && [ $T -ge $ASLEEP ] && [ $T -lt $ON ]; then T=$((ON + 2)); fi
          echo "$T.00 0" > "$PHONEBOX_UPTIME"
          if [ $T -ge $REMOVED ]; then rm -f "$PHONEBOX_DIR/phonebox-usb.sh"; fi
          if [ $T -ge $KILLED ]; then KILLED=99999; echo "stopped at $T" >> "$PHONEBOX_DIR/calls"; kill -TERM $$; fi
          if [ $T -gt $END ]; then exit 0; fi
        }
        """;

    private static string? Shell => OperatingSystem.IsWindows()
        ? new[] { @"C:\Program Files\Git\bin\sh.exe", @"C:\Program Files\Git\usr\bin\sh.exe" }.FirstOrDefault(File.Exists)
        : "/bin/sh";

    /// <summary>Runs the script on the simulated phone; null without a shell. Calls: what it asked of the phone, in order.</summary>
    private async Task<string[]?> RunScript(string phone)
    {
        if (Shell is not { } shell) return null; // a Windows computer without Git: nothing here runs a shell script
        File.WriteAllText(Path.Combine(_dir, "phone.sh"), Phone.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(_dir, "phonebox-usb.sh"), AdbReverse.UsbScriptText); // where the agent puts it
        var start = new ProcessStartInfo(shell);
        foreach (var a in new[] { "-c", "cd \"$TEST_DIR\" && . ./phone.sh && . ./phonebox-usb.sh" }) start.ArgumentList.Add(a); // RunAsync sets its own folder
        start.Environment["TEST_DIR"] = _dir.Replace('\\', '/');
        foreach (var pair in ("HOST=9999 GONE=9999 OFF=9999 WALL=0 LAPTOP=0 ASLEEP=0 PORT=1 APP=1 CMDLOCK=1 REMOVED=99999 KILLED=99999 END=110 "
            + "PHONEBOX_DIR=. PHONEBOX_UPTIME=./uptime " + phone).Split(' '))
            start.Environment[pair.Split('=')[0]] = pair.Split('=')[1];
        var result = await ToolProcess.RunAsync(start, TimeSpan.FromSeconds(100), CancellationToken.None);
        Assert.Equal((0, ""), (result.ExitCode, result.Error));
        var calls = File.Exists(Path.Combine(_dir, "calls")) ? File.ReadAllLines(Path.Combine(_dir, "calls")) : [];

        // The wake lock: asked in the form the app's receiver takes, and let go at the end. While the app holds it, asked
        // again often enough that its one-minute timeout never ends it early. Android's own (an older app) is counted, so
        // it is taken once and let go once.
        var locks = calls.Where(c => c.StartsWith("lock", StringComparison.Ordinal)).Select(c => c.Split(' ')).ToArray(); // lock <app|cmd> <1|0> at <T>
        Assert.DoesNotContain(locks, l => l[2] == "wrong");
        var by = phone.Contains("APP=0") ? phone.Contains("CMDLOCK=0") ? "" : "cmd" : "app"; // who can hold it
        Assert.All(locks, l => Assert.Equal(by, l[1]));
        if (by != "" && calls.Contains("role source")) Assert.Contains(locks, l => l[2] == "1"); // held while it tried
        if (locks.Length > 0) Assert.Equal("0", locks[^1][2]);
        for (var i = 1; i < locks.Length; i++)
            if (locks[i - 1][2] == "1")
            {
                if (by == "app") Assert.True(int.Parse(locks[i][4]) - int.Parse(locks[i - 1][4]) < 60, string.Join(' ', locks[i]));
                else Assert.Equal("0", locks[i][2]);
            }
        return calls;
    }

    private string? ScriptLog => File.Exists(Path.Combine(_dir, "phonebox-usb.log")) ? File.ReadAllText(Path.Combine(_dir, "phonebox-usb.log")) : null;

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
    [InlineData("ON=10 HOST=27 APP=0", 1, "computer found after 1 replug(s)")]  // an app from before its wake receiver
    [InlineData("ON=11 HOST=81 APP=0 CMDLOCK=0", 4, "no wake lock")]           // and an Android without its own: it still works
    public async Task TheScriptReplugsOnlyAPortThatStoppedLookingLikeAComputer(string phone, int replugs, string? says)
    {
        if (await RunScript(phone) is not { } calls) return;
        Assert.Equal(replugs, calls.Count(c => c == "role source"));
        if (says is not null) Assert.Contains(says, ScriptLog);
        if (phone.Contains("CMDLOCK=0")) Assert.Contains("computer found after 4 replug(s)", ScriptLog);
        Assert.Equal(calls.Contains("role sink"), phone.Contains("LAPTOP")); // a role the other side took is given back
    }

    [Fact]
    public async Task TheScriptEndsByItselfWhenItsFileIsGone()
    {
        // turned off while the agent could not reach the script, or while it was still starting: the agent deletes its
        // file, and the script ends at its next round, with nothing left behind
        if (await RunScript("ON=10 END=290 REMOVED=40") is not { } calls) return;
        Assert.InRange(calls.Count(c => c == "role source"), 1, 2); // 15 without it
        Assert.Null(ScriptLog);
        Assert.False(File.Exists(Path.Combine(_dir, "phonebox-usb.pid")));
    }

    [Fact]
    public async Task AScriptStoppedInTheMiddleOfAReplugGivesThePortBack()
    {
        if (await RunScript("ON=10 END=290 KILLED=21") is not { } calls) return;
        Assert.Equal(new[] { "role source", "stopped at 22", "role sink" }, calls.Where(c => !c.StartsWith("lock", StringComparison.Ordinal)));
        Assert.Contains("replug 1 of 15", ScriptLog); // replaced by a newer one: its log stays
    }
}
