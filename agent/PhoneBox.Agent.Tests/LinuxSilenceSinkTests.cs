using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace PhoneBox.Agent.Tests;

public sealed class LinuxSilenceSinkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pb-silence-sink-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string RecoveryFile => Path.Combine(_dir, "listen-silence-recovery.json");

    [Fact]
    public void ParsesDefaultSinkIdAndNameAndFirstNonVirtualSink()
    {
        const string wpctlSample = """
            id 57, type PipeWire:Interface:Node
                node.name = "alsa_output.pci-0000_00_1b.0.hdmi-stereo"
            """;
        Assert.Equal(57, LinuxSilenceSink.ParseDefaultSinkId(wpctlSample));
        Assert.Null(LinuxSilenceSink.ParseDefaultSinkId(""));

        const string pactlInfo = """
            Server Name: PulseAudio (on PipeWire 1.0.5)
            Default Sink: alsa_output.pci-0000_00_1b.0.hdmi-stereo
            Default Source: alsa_input.usb
            """;
        Assert.Equal("alsa_output.pci-0000_00_1b.0.hdmi-stereo", LinuxSilenceSink.ParseDefaultSinkName(pactlInfo));
        Assert.Null(LinuxSilenceSink.ParseDefaultSinkName("Default Sink: (null)"));

        const string dump = """
            [
              { "id": 72, "info": { "props": { "media.class": "Audio/Sink", "node.name": "phonebox-phone-audio" } } },
              { "id": 57, "info": { "props": { "media.class": "Audio/Sink", "node.name": "alsa_output.hdmi" } } }
            ]
            """;
        Assert.Equal(72, LinuxSilenceSink.ParseSinkNodeId(dump, LinuxSilenceSink.SinkNodeName));
        Assert.Equal(57, LinuxSilenceSink.ParseFirstNonVirtualSinkId(dump, LinuxSilenceSink.SinkNodeName));
    }

    [Fact]
    public void FilterSinkInputsOnSinkMovesOnlyStreamsOnDefaultSink()
    {
        const string sinksShort = """
            57	alsa_output.speakers	PipeWire	s32le 2ch 48000Hz	RUNNING
            63	alsa_output.headphones	PipeWire	s32le 2ch 48000Hz	RUNNING
            """;
        const string inputsShort = """
            84	57	72	PipeWire	float32le 2ch 48000Hz
            91	63	73	PipeWire	float32le 2ch 48000Hz
            95	57	74	PipeWire	s16le 2ch 44100Hz
            """;

        // Stream 91 was explicitly routed to headphones (sink 63) and must NOT be touched.
        Assert.Equal([84, 95], LinuxSilenceSink.FilterSinkInputsOnSink(sinksShort, inputsShort, "alsa_output.speakers"));
        Assert.Equal([91], LinuxSilenceSink.FilterSinkInputsOnSink(sinksShort, inputsShort, "alsa_output.headphones"));
        Assert.Empty(LinuxSilenceSink.FilterSinkInputsOnSink(sinksShort, inputsShort, "missing.sink"));
    }

    [Fact]
    public void SilenceSpeakersWantedRequiresLinuxOptInAndBothWidgetOptions()
    {
        static JsonElement BoolOpt(bool value) => JsonDocument.Parse(value ? "true" : "false").RootElement.Clone();

        var widget = new WidgetConfig { Id = "m", Type = "media", Options = new() };
        var cfg = new AgentConfig
        {
            Pages =
            [
                new PageConfig
                {
                    Id = "home",
                    Enabled = true,
                    Widgets = [widget],
                },
            ],
        };

        // Desktop opt-in off -> false even with widget options on
        widget.Options["listen"] = BoolOpt(true);
        widget.Options["silenceSpeakers"] = BoolOpt(true);
        Assert.False(ControlDeck.SilenceSpeakersWanted(cfg, null, "home/m"));

        cfg.Controls.LinuxListening = true;
        Assert.Equal(OperatingSystem.IsLinux(), ControlDeck.SilenceSpeakersWanted(cfg, null, "home/m"));

        // silenceSpeakers off -> false
        widget.Options["silenceSpeakers"] = BoolOpt(false);
        Assert.False(ControlDeck.SilenceSpeakersWanted(cfg, null, "home/m"));

        // listen off while silenceSpeakers on -> false
        widget.Options["listen"] = BoolOpt(false);
        widget.Options["silenceSpeakers"] = BoolOpt(true);
        Assert.False(ControlDeck.SilenceSpeakersWanted(cfg, null, "home/m"));

        // Wrong widget key -> false
        widget.Options["listen"] = BoolOpt(true);
        Assert.False(ControlDeck.SilenceSpeakersWanted(cfg, null, "home/other"));
    }

    [Fact]
    public async Task RefCountedLeasesShareVirtualSinkAndRestoreOnlyMovedStreamsOnLastRelease()
    {
        var fake = new FakeSystem();
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        var lease1 = await sink.AcquireAsync(CancellationToken.None);
        var lease2 = await sink.AcquireAsync(CancellationToken.None);

        // Only one virtual sink was started and recovery file exists.
        Assert.Equal(1, fake.StartCount);
        Assert.True(File.Exists(RecoveryFile));
        Assert.Contains("pactl move-sink-input 84 phonebox-phone-audio", fake.Commands);
        Assert.DoesNotContain("pactl move-sink-input 91 phonebox-phone-audio", fake.Commands);

        // Releasing the first lease keeps the sink alive for the second phone.
        await lease1.DisposeAsync();
        Assert.Equal(0, fake.KillCount);
        Assert.True(File.Exists(RecoveryFile));

        // Releasing the last lease restores default sink, moves only stream 84 back, kills pw-cat, deletes recovery file.
        await lease2.DisposeAsync();
        Assert.Equal(1, fake.KillCount);
        Assert.Contains("wpctl set-default 57", fake.Commands);
        Assert.Contains("pactl move-sink-input 84 alsa_output.speakers", fake.Commands);
        Assert.DoesNotContain("pactl move-sink-input 91 alsa_output.speakers", fake.Commands);
        Assert.False(File.Exists(RecoveryFile));
    }

    [Fact]
    public async Task FailsClosedWhenSetDefaultFails()
    {
        var fake = new FakeSystem { FailSetDefault = true };
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        await Assert.ThrowsAsync<ListenDeviceUnavailableException>(() => sink.AcquireAsync(CancellationToken.None));
        Assert.Equal(1, fake.KillCount);
        Assert.False(File.Exists(RecoveryFile));
    }

    [Fact]
    public async Task StartupRecoveryRestoresSavedSinkAndKillsOrphanProcess()
    {
        Directory.CreateDirectory(_dir);
        var saved = new LinuxSilenceSink.RecoveryState(4242, 99999, 57, "alsa_output.speakers", [84]);
        await File.WriteAllTextAsync(RecoveryFile, JsonSerializer.Serialize(saved));

        var fake = new FakeSystem { AlivePids = { 4242 } };
        fake.InputSinks[84] = 72; // stream 84 is still attached to the orphaned virtual sink
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        await sink.RecoverOnStartupAsync();

        Assert.Contains("wpctl set-default 57", fake.Commands);
        Assert.Contains("pactl move-sink-input 84 alsa_output.speakers", fake.Commands);
        Assert.Equal(1, fake.KillCount);
        Assert.False(File.Exists(RecoveryFile));
    }

    [Fact]
    public void DisposeIsIdempotent()
    {
        var fake = new FakeSystem();
        var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);
        sink.Dispose();
        sink.Dispose();
    }

    [Fact]
    public async Task RejectsAcquireWhenPreviousDefaultCannotBeIdentified()
    {
        var fake = new FakeSystem { FailReadDefault = true };
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        await Assert.ThrowsAsync<ListenDeviceUnavailableException>(() => sink.AcquireAsync(CancellationToken.None));
        Assert.Equal(0, fake.StartCount);
        Assert.DoesNotContain(fake.Commands, c => c.StartsWith("wpctl set-default", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RejectsAcquireWhenRecoveryWriteFailsWithoutChangingDefault()
    {
        Directory.CreateDirectory(_dir);
        var blocker = Path.Combine(_dir, "not-a-dir");
        await File.WriteAllTextAsync(blocker, "x");
        var badRecoveryPath = Path.Combine(blocker, "listen-silence-recovery.json");

        var fake = new FakeSystem();
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, badRecoveryPath, pollDelayMs: 1);

        await Assert.ThrowsAsync<ListenDeviceUnavailableException>(() => sink.AcquireAsync(CancellationToken.None));
        Assert.Equal(1, fake.KillCount);
        Assert.DoesNotContain(fake.Commands, c => c.StartsWith("wpctl set-default", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReleasePreservesPerAppRouteChangedDuringLease()
    {
        var fake = new FakeSystem();
        fake.InputSinks[85] = 57; // second stream also on speakers initially
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        var lease = await sink.AcquireAsync(CancellationToken.None);
        Assert.Equal(72, fake.InputSinks[84]);
        Assert.Equal(72, fake.InputSinks[85]);

        // While listening, user explicitly routes stream 84 to headphones (63); stream 85 stays on virtual sink (72).
        fake.InputSinks[84] = 63;

        await lease.DisposeAsync();
        Assert.Equal(63, fake.InputSinks[84]); // preserved!
        Assert.Equal(57, fake.InputSinks[85]); // restored!
        Assert.DoesNotContain("pactl move-sink-input 84 alsa_output.speakers", fake.Commands);
        Assert.Contains("pactl move-sink-input 85 alsa_output.speakers", fake.Commands);
    }

    [Fact]
    public async Task ReleaseKeepsRecoveryStateWhenRestoreFailsAndRetriesOnNextAcquire()
    {
        var fake = new FakeSystem();
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        var lease = await sink.AcquireAsync(CancellationToken.None);

        // Simulate transient failure restoring default sink (both wpctl and pactl fail).
        fake.FailRestoreDefault = true;
        await lease.DisposeAsync();

        // Recovery file must remain on disk and orphan must not be silently forgotten.
        Assert.True(File.Exists(RecoveryFile));
        Assert.Equal(0, fake.KillCount);

        // Still failing -> new Acquire refuses to overwrite recovery state.
        await Assert.ThrowsAsync<ListenDeviceUnavailableException>(() => sink.AcquireAsync(CancellationToken.None));
        Assert.True(File.Exists(RecoveryFile));

        // Once PipeWire recovers, next Acquire finishes prior restoration first and then acquires cleanly.
        fake.FailRestoreDefault = false;
        await using var lease2 = await sink.AcquireAsync(CancellationToken.None);
        Assert.Equal(1, fake.KillCount); // previous orphan killed during retry
        Assert.Equal(2, fake.StartCount); // new sink started cleanly
    }

    [Fact]
    public async Task FailsClosedWhenSetDefaultFailsStillRestoresDefaultOnRollback()
    {
        var fake = new FakeSystem { FailSetDefault = true };
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        await Assert.ThrowsAsync<ListenDeviceUnavailableException>(() => sink.AcquireAsync(CancellationToken.None));
        Assert.Contains("wpctl set-default 57", fake.Commands);
        Assert.Equal(1, fake.KillCount);
        Assert.False(File.Exists(RecoveryFile));
    }

    [Fact]
    public async Task FailsClosedWhenPactlListFailsAndRestoresDefault()
    {
        var fake = new FakeSystem { FailPactlListInputs = true };
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        await Assert.ThrowsAsync<ListenDeviceUnavailableException>(() => sink.AcquireAsync(CancellationToken.None));
        Assert.Contains("wpctl set-default 57", fake.Commands);
        Assert.Equal(1, fake.KillCount);
        Assert.False(File.Exists(RecoveryFile));
    }

    [Fact]
    public async Task FailsClosedWhenMoveFailsForStreamStillOnSpeakers()
    {
        var fake = new FakeSystem();
        fake.InputSinks[85] = 57;
        fake.FailMoveInputs.Add(85); // 84 succeeds, 85 fails and remains on speakers
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        await Assert.ThrowsAsync<ListenDeviceUnavailableException>(() => sink.AcquireAsync(CancellationToken.None));
        Assert.Contains("wpctl set-default 57", fake.Commands);
        Assert.Equal(57, fake.InputSinks[84]); // already-moved stream rolled back
        Assert.Equal(1, fake.KillCount);
        Assert.False(File.Exists(RecoveryFile));
    }

    [Fact]
    public async Task SucceedsWhenFailedMoveWasStreamThatEndedBeforeMove()
    {
        var fake = new FakeSystem();
        fake.InputSinks[85] = 57;
        fake.VanishOnMoveInputs.Add(85); // stream 85 ends before move completes
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        await using var lease = await sink.AcquireAsync(CancellationToken.None);
        Assert.Equal(72, fake.InputSinks[84]);
        Assert.False(fake.InputSinks.ContainsKey(85));
    }

    [Fact]
    public async Task FailsClosedWhenPulseDefaultDoesNotSwitch()
    {
        var fake = new FakeSystem { NeverSwitchPulseDefault = true };
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        await Assert.ThrowsAsync<ListenDeviceUnavailableException>(() => sink.AcquireAsync(CancellationToken.None));
        Assert.Contains("wpctl set-default 57", fake.Commands);
        Assert.Equal(57, fake.InputSinks[84]);
        Assert.Equal(1, fake.KillCount);
        Assert.False(File.Exists(RecoveryFile));
    }

    [Fact]
    public async Task ListenWhenCaptureToolsUnavailableReturns503WithoutChangingSink()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(_dir);
        var cfgPath = Path.Combine(_dir, "config.json");
        await File.WriteAllTextAsync(cfgPath, """
            {
              "controls": { "allowListening": true, "linuxListening": true },
              "pages": [{
                "id": "home",
                "enabled": true,
                "widgets": [{ "id": "m", "type": "media", "options": { "listen": true, "silenceSpeakers": true } }]
              }]
            }
            """);

        var fake = new FakeSystem();
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);
        using var native = new UnavailableListenNative();
        using var deck = new ControlDeck(new ConfigStore(cfgPath), native, NullLogger<ControlDeck>.Instance, silenceSink: sink);

        var ctx = new DefaultHttpContext();
        var body = new MemoryStream();
        ctx.Response.Body = body;

        await deck.Listen(null, "home/m", ctx.Response, CancellationToken.None);

        Assert.Equal(503, ctx.Response.StatusCode);
        Assert.Contains("pulseaudio-utils", System.Text.Encoding.UTF8.GetString(body.ToArray()));
        Assert.Equal(0, fake.StartCount);
        Assert.Empty(fake.Commands);
        Assert.False(File.Exists(RecoveryFile));
    }

#if !WINDOWS
    [Fact]
    public async Task PortableDeckNativePrefersNativePipeWireAndUsesArgumentListFlags()
    {
        if (!OperatingSystem.IsLinux()) return;
        var sound = new byte[PortableDeckNative.ListenRate / 25 * 4];
        for (var i = 0; i < sound.Length; i += 2) sound[i + 1] = 0x10;
        var pwArgs = new List<string>();
        var pulseArgs = new List<string>();
        using var media = new MediaMonitor(NullLogger<MediaMonitor>.Instance);
        using var native = new PortableDeckNative(
            new AudioControl(), media, _ => null, pulse: null,
            captureStarter: a => { pulseArgs.Add(string.Join(' ', a)); return null; },
            pipeWireDefaultSink: () => "alsa_output.speakers",
            pipeWireCaptureStarter: a => { pwArgs.AddRange(a); return new(new MemoryStream(sound), () => { }); });

        Assert.Null(native.ListenUnavailableReason());
        var packets = new List<DeckAudioPacket>();
        await foreach (var p in native.Listen(CancellationToken.None)) packets.Add(p);

        Assert.Single(packets);
        Assert.Contains("--record", pwArgs);
        Assert.Contains("--raw", pwArgs);
        Assert.Contains("--target=alsa_output.speakers", pwArgs);
        Assert.Contains(pwArgs, a => a.Contains("stream.capture.sink=true", StringComparison.Ordinal)
            && a.Contains("node.dont-reconnect=true", StringComparison.Ordinal)
            && a.Contains("node.dont-fallback=true", StringComparison.Ordinal));
        Assert.Empty(pulseArgs);
    }

    [Fact]
    public void PortableDeckNativeReportsUnavailableWhenNeitherPipeWireNorPulseToolsExist()
    {
        using var media = new MediaMonitor(NullLogger<MediaMonitor>.Instance);
        using var native = new PortableDeckNative(
            new AudioControl(), media, _ => null, pulse: null,
            pipeWireDefaultSink: () => null,
            pipeWireCaptureStarter: _ => null);
        var reason = native.ListenUnavailableReason();
        Assert.NotNull(reason);
        if (OperatingSystem.IsLinux())
        {
            Assert.Contains("PipeWire", reason);
            Assert.Contains("pulseaudio-utils", reason);
        }
    }
#endif

    [Fact]
    public void ParsesDefaultSinkNameFromWpctlAndRejectsMicrophones()
    {
        const string validSink = """
            id 57, type PipeWire:Interface:Node
              * media.class = "Audio/Sink"
              * node.name = "alsa_output.pci-0000_00_1b.0.hdmi-stereo"
              * object.serial = "57"
            """;
        Assert.Equal("alsa_output.pci-0000_00_1b.0.hdmi-stereo", LinuxSilenceSink.ParseDefaultSinkNameFromWpctl(validSink));

        const string microphone = """
            id 58, type PipeWire:Interface:Node
              * media.class = "Audio/Source"
              * node.name = "alsa_input.usb-mic"
            """;
        Assert.Null(LinuxSilenceSink.ParseDefaultSinkNameFromWpctl(microphone));
        Assert.Null(LinuxSilenceSink.ParseDefaultSinkNameFromWpctl("id 57\n media.class = \"Audio/Sink\"\n node.name = \"--bad-flag\""));
    }

    [Fact]
    public async Task NativePipeWireWithoutPactlMovesAndRestoresOnlyStreamsOnDefaultSink()
    {
        var fake = new FakeSystem { HasPwMetadata = true, HasPactl = false };
        fake.InputSinks[85] = 57; // second stream on speakers; 91 is on headphones (63)
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        var lease = await sink.AcquireAsync(CancellationToken.None);
        Assert.Equal(72, fake.InputSinks[84]);
        Assert.Equal(72, fake.InputSinks[85]);
        Assert.Equal(63, fake.InputSinks[91]); // headphones untouched
        Assert.Contains("pw-metadata 84 target.object 7200", fake.Commands);
        Assert.Contains("pw-metadata 85 target.object 7200", fake.Commands);
        Assert.DoesNotContain(fake.Commands, c => c.StartsWith("pactl", StringComparison.Ordinal));

        // While listening, user explicitly routes stream 84 to headphones (63).
        fake.InputSinks[84] = 63;

        await lease.DisposeAsync();
        Assert.Equal(63, fake.InputSinks[84]); // explicit user route preserved!
        Assert.Equal(57, fake.InputSinks[85]); // restored via pw-metadata -d!
        Assert.DoesNotContain("pw-metadata -d 84 target.object", fake.Commands);
        Assert.Contains("pw-metadata -d 85 target.object", fake.Commands);
        Assert.False(File.Exists(RecoveryFile));
    }

    [Fact]
    public async Task RecoveryPersistsCandidateStreamsBeforeMoveRuns()
    {
        List<int>? persistedAtMoveTime = null;
        var fake = new FakeSystem { HasPwMetadata = true, HasPactl = false };
        fake.OnMoveAttempt = _ =>
        {
            if (File.Exists(RecoveryFile))
            {
                var state = JsonSerializer.Deserialize<LinuxSilenceSink.RecoveryState>(File.ReadAllText(RecoveryFile));
                persistedAtMoveTime = state?.MovedInputs;
            }
        };
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        await using var lease = await sink.AcquireAsync(CancellationToken.None);
        Assert.NotNull(persistedAtMoveTime);
        Assert.Contains(84, persistedAtMoveTime);
    }

    [Fact]
    public async Task RestoreFallsBackToPipeWireNameLookupWhenSavedNumericIdIsStale()
    {
        var fake = new FakeSystem { HasPwMetadata = true, HasPactl = false };
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        var lease = await sink.AcquireAsync(CancellationToken.None);

        // Simulate PipeWire restarting / reassigning node IDs: old ID 57 now belongs to another sink,
        // while alsa_output.speakers is now node 61.
        fake.StaleNumericId57 = true;
        fake.SpeakersNodeId = 61;

        await lease.DisposeAsync();
        Assert.Contains("wpctl set-default 57", fake.Commands);
        Assert.Contains("wpctl set-default 61", fake.Commands);
        Assert.Equal(61, fake.CurrentDefaultId);
        Assert.False(File.Exists(RecoveryFile));
    }

    private sealed class UnavailableListenNative : IDeckNative
    {
        public string? ListenUnavailableReason() =>
            "Listen to PC audio on Linux requires PipeWire with pulseaudio-utils (pactl and parec). Install pulseaudio-utils and try again.";
        public async IAsyncEnumerable<DeckAudioPacket> Listen([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield break;
        }
        public DeckAudio Audio() => new(true, null, [], [], null);
        public bool Device(string id, int? volume, bool? muted, int? channel = null) => true;
        public bool Session(string id, int? volume, bool? muted) => true;
        public bool DefaultDevice(string id, int? role = null) => true;
        public IReadOnlyList<DeckMonitor> Monitors() => [];
        public bool Brightness(string id, int value) => true;
        public IReadOnlyList<DeckItem> PowerPlans() => [];
        public Task<bool> PlatformAction(string kind, string target, string? argument, int value, CancellationToken ct) => Task.FromResult(true);
        public Task<IReadOnlyList<DeckMedia>> Media(CancellationToken ct) => Task.FromResult<IReadOnlyList<DeckMedia>>([]);
        public Task<bool> MediaAction(string id, string action, long value, CancellationToken ct) => Task.FromResult(true);
        public void Play(string id, string file, string? device, int volume) { }
        public void StopSound(string? id) { }
        public IReadOnlyList<DeckItem> MidiPorts() => [];
        public void Midi(int port, string message, int value) { }
        public void Dispose() { }
    }

    private sealed class FakeSystem : ISilenceSinkSystem
    {
        public bool IsLinux => true;
        public bool HasPwMetadata { get; init; }
        public bool HasPactl { get; init; } = true;
        public bool FailSetDefault { get; init; }
        public bool FailReadDefault { get; init; }
        public bool FailRestoreDefault { get; set; }
        public bool FailPactlListInputs { get; init; }
        public bool NeverSwitchPulseDefault { get; init; }
        public bool StaleNumericId57 { get; set; }
        public int SpeakersNodeId { get; set; } = 57;
        public int CurrentDefaultId { get; private set; } = 57;
        public Action<int>? OnMoveAttempt { get; set; }
        public HashSet<int> FailMoveInputs { get; } = [];
        public HashSet<int> VanishOnMoveInputs { get; } = [];
        public int StartCount { get; private set; }
        public int KillCount { get; private set; }
        public HashSet<int> AlivePids { get; } = [];
        public List<string> Commands { get; } = [];
        public Dictionary<int, int> InputSinks { get; } = new() { [84] = 57, [91] = 63 };

        public bool Has(string tool) => tool switch
        {
            "pw-metadata" => HasPwMetadata,
            "pactl" => HasPactl,
            _ => true,
        };

        private string CurrentDefaultName() => CurrentDefaultId switch
        {
            72 => LinuxSilenceSink.SinkNodeName,
            57 when StaleNumericId57 => "alsa_output.wrong_hdmi",
            var id when id == SpeakersNodeId => "alsa_output.speakers",
            63 => "alsa_output.headphones",
            _ => "alsa_output.speakers",
        };

        public Task<string?> RunAsync(string tool, CancellationToken ct, params string[] args)
        {
            var cmd = $"{tool} {string.Join(' ', args)}".Trim();
            Commands.Add(cmd);

            if (tool == "wpctl" && args is ["inspect", "@DEFAULT_AUDIO_SINK@"])
            {
                if (FailReadDefault) return Task.FromResult<string?>(null);
                return Task.FromResult<string?>(
                    $"id {CurrentDefaultId}, type PipeWire:Interface:Node\n  * media.class = \"Audio/Sink\"\n  * node.name = \"{CurrentDefaultName()}\"");
            }

            if (tool == "wpctl" && args is ["set-default", var target] && int.TryParse(target, out var targetId))
            {
                if (targetId == 72 && FailSetDefault) return Task.FromResult<string?>(null);
                if (targetId != 72 && FailRestoreDefault) return Task.FromResult<string?>(null);
                CurrentDefaultId = targetId;
                return Task.FromResult<string?>("");
            }

            if (tool == "pw-metadata" && args is [var idStr, "target.object", var serialStr] && int.TryParse(idStr, out var pwStreamId))
            {
                OnMoveAttempt?.Invoke(pwStreamId);
                if (VanishOnMoveInputs.Contains(pwStreamId))
                {
                    InputSinks.Remove(pwStreamId);
                    return Task.FromResult<string?>(null);
                }
                if (FailMoveInputs.Contains(pwStreamId))
                    return Task.FromResult<string?>(null);
                if (serialStr == "7200") InputSinks[pwStreamId] = 72;
                return Task.FromResult<string?>("");
            }

            if (tool == "pw-metadata" && args is ["-d", var delIdStr, "target.object"] && int.TryParse(delIdStr, out var restoreStreamId))
            {
                InputSinks[restoreStreamId] = CurrentDefaultId;
                return Task.FromResult<string?>("");
            }

            if (tool == "pactl" && args is ["set-default-sink", var sinkName])
            {
                if (FailRestoreDefault) return Task.FromResult<string?>(null);
                CurrentDefaultId = sinkName == LinuxSilenceSink.SinkNodeName ? 72 : SpeakersNodeId;
                return Task.FromResult<string?>("");
            }

            if (tool == "pactl" && args is ["move-sink-input", var inputStr, var destSink])
            {
                if (int.TryParse(inputStr, out var inputId))
                {
                    OnMoveAttempt?.Invoke(inputId);
                    if (destSink == LinuxSilenceSink.SinkNodeName && VanishOnMoveInputs.Contains(inputId))
                    {
                        InputSinks.Remove(inputId);
                        return Task.FromResult<string?>(null);
                    }
                    if (destSink == LinuxSilenceSink.SinkNodeName && FailMoveInputs.Contains(inputId))
                        return Task.FromResult<string?>(null);

                    InputSinks[inputId] = destSink switch
                    {
                        LinuxSilenceSink.SinkNodeName => 72,
                        "alsa_output.speakers" => SpeakersNodeId,
                        "alsa_output.headphones" => 63,
                        _ => InputSinks.GetValueOrDefault(inputId, SpeakersNodeId),
                    };
                }
                return Task.FromResult<string?>("");
            }

            if (tool == "pw-dump")
            {
                var nodes = new List<object>
                {
                    new { id = SpeakersNodeId, type = "PipeWire:Interface:Node", info = new { props = new Dictionary<string, object> { ["media.class"] = "Audio/Sink", ["node.name"] = "alsa_output.speakers", ["object.serial"] = SpeakersNodeId * 100 } } },
                    new { id = 63, type = "PipeWire:Interface:Node", info = new { props = new Dictionary<string, object> { ["media.class"] = "Audio/Sink", ["node.name"] = "alsa_output.headphones", ["object.serial"] = 6300 } } },
                };
                if (StaleNumericId57)
                    nodes.Add(new { id = 57, type = "PipeWire:Interface:Node", info = new { props = new Dictionary<string, object> { ["media.class"] = "Audio/Sink", ["node.name"] = "alsa_output.wrong_hdmi", ["object.serial"] = 5700 } } });
                if (AlivePids.Count > 0)
                    nodes.Add(new { id = 72, type = "PipeWire:Interface:Node", info = new { props = new Dictionary<string, object> { ["media.class"] = "Audio/Sink", ["node.name"] = LinuxSilenceSink.SinkNodeName, ["object.serial"] = 7200 } } });
                foreach (var kv in InputSinks)
                {
                    nodes.Add(new { id = kv.Key, type = "PipeWire:Interface:Node", info = new { props = new Dictionary<string, object> { ["media.class"] = "Stream/Output/Audio", ["node.name"] = $"app-{kv.Key}" } } });
                    nodes.Add(new Dictionary<string, object>
                    {
                        ["id"] = 900 + kv.Key,
                        ["type"] = "PipeWire:Interface:Link",
                        ["info"] = new Dictionary<string, object> { ["output-node-id"] = kv.Key, ["input-node-id"] = kv.Value },
                    });
                }
                return Task.FromResult<string?>(JsonSerializer.Serialize(nodes));
            }

            if (tool == "pactl" && args is ["info"])
            {
                if (FailReadDefault) return Task.FromResult<string?>(null);
                return Task.FromResult<string?>(CurrentDefaultId == 72 && !NeverSwitchPulseDefault
                    ? "Server Name: PulseAudio (on PipeWire 1.0)\nDefault Sink: phonebox-phone-audio\n"
                    : "Server Name: PulseAudio (on PipeWire 1.0)\nDefault Sink: alsa_output.speakers\n");
            }

            if (tool == "pactl" && args is ["list", "short", "sinks"])
            {
                var lines = $"{SpeakersNodeId}\talsa_output.speakers\tPipeWire\n63\talsa_output.headphones\tPipeWire\n";
                if (AlivePids.Count > 0) lines += "72\tphonebox-phone-audio\tPipeWire\n";
                return Task.FromResult<string?>(lines);
            }

            if (tool == "pactl" && args is ["list", "short", "sink-inputs"])
            {
                if (FailPactlListInputs) return Task.FromResult<string?>(null);
                return Task.FromResult<string?>(string.Join('\n', InputSinks.Select(kv => $"{kv.Key}\t{kv.Value}\t1\tPipeWire")) + "\n");
            }

            return Task.FromResult<string?>("");
        }

        public (int Pid, long? StartTime)? StartVirtualSink(string nodeName, string description)
        {
            StartCount++;
            var pid = 1000 + StartCount;
            AlivePids.Add(pid);
            return (pid, 12345L);
        }

        public bool IsOurSinkProcess(int pid, string nodeName, long? startTime) => AlivePids.Contains(pid);

        public void Kill(int pid)
        {
            if (AlivePids.Remove(pid)) KillCount++;
        }
    }
}
