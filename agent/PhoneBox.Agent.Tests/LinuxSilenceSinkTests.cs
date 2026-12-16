using System.Text.Json;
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
        using var sink = new LinuxSilenceSink(fake, NullLogger.Instance, RecoveryFile, pollDelayMs: 1);

        await sink.RecoverOnStartupAsync();

        Assert.Contains("wpctl set-default 57", fake.Commands);
        Assert.Contains("pactl move-sink-input 84 alsa_output.speakers", fake.Commands);
        Assert.Equal(1, fake.KillCount);
        Assert.False(File.Exists(RecoveryFile));
    }

    private sealed class FakeSystem : ISilenceSinkSystem
    {
        public bool IsLinux => true;
        public bool FailSetDefault { get; init; }
        public int StartCount { get; private set; }
        public int KillCount { get; private set; }
        public HashSet<int> AlivePids { get; } = [];
        public List<string> Commands { get; } = [];
        private bool _defaultIsVirtual;

        public bool Has(string tool) => true;

        public Task<string?> RunAsync(string tool, CancellationToken ct, params string[] args)
        {
            var cmd = $"{tool} {string.Join(' ', args)}".Trim();
            Commands.Add(cmd);

            if (tool == "wpctl" && args is ["inspect", "@DEFAULT_AUDIO_SINK@"])
                return Task.FromResult<string?>(_defaultIsVirtual
                    ? "id 72, type PipeWire:Interface:Node\n    node.name = \"phonebox-phone-audio\""
                    : "id 57, type PipeWire:Interface:Node\n    node.name = \"alsa_output.speakers\"");

            if (tool == "wpctl" && args is ["set-default", var target])
            {
                if (target == "72" && FailSetDefault) return Task.FromResult<string?>(null);
                _defaultIsVirtual = target == "72";
                return Task.FromResult<string?>("");
            }

            if (tool == "pw-dump")
                return Task.FromResult<string?>("""
                    [
                      { "id": 57, "info": { "props": { "media.class": "Audio/Sink", "node.name": "alsa_output.speakers" } } },
                      { "id": 72, "info": { "props": { "media.class": "Audio/Sink", "node.name": "phonebox-phone-audio" } } }
                    ]
                    """);

            if (tool == "pactl" && args is ["info"])
                return Task.FromResult<string?>(_defaultIsVirtual
                    ? "Server Name: PulseAudio (on PipeWire 1.0)\nDefault Sink: phonebox-phone-audio\n"
                    : "Server Name: PulseAudio (on PipeWire 1.0)\nDefault Sink: alsa_output.speakers\n");

            if (tool == "pactl" && args is ["list", "short", "sinks"])
                return Task.FromResult<string?>("57\talsa_output.speakers\tPipeWire\n63\talsa_output.headphones\tPipeWire\n");

            if (tool == "pactl" && args is ["list", "short", "sink-inputs"])
                return Task.FromResult<string?>("84\t57\t1\tPipeWire\n91\t63\t2\tPipeWire\n");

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
