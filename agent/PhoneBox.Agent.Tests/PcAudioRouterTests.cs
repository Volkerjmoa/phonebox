using System.Text.Json;
using Xunit;

namespace PhoneBox.Agent.Tests;

public sealed class PcAudioRouterTests
{
    [Fact]
    public void ParsesDefaultSinkIdFromWpctlInspect()
    {
        const string sample = """
            id 57, type PipeWire:Interface:Node
                alsa.card = "0"
                node.name = "alsa_output.pci-0000_00_1b.0.hdmi-stereo"
            """;
        Assert.Equal(57, PcAudioRouter.ParseDefaultSinkId(sample));
        Assert.Null(PcAudioRouter.ParseDefaultSinkId(""));
        Assert.Null(PcAudioRouter.ParseDefaultSinkId("not an id line"));
    }

    [Fact]
    public void FindsVirtualSinkNodeIdInPwDumpJson()
    {
        const string dump = """
            [
              { "id": 57, "info": { "props": { "node.name": "alsa_output.hdmi" } } },
              { "id": 71, "info": null },
              { "id": 72, "info": { "props": { "node.name": "phonebox-phone-audio", "node.description": "PhoneBox (Phone)" } } }
            ]
            """;
        Assert.Equal(72, PcAudioRouter.ParseSinkNodeId(dump, PcAudioRouter.SinkNodeName));
        Assert.Null(PcAudioRouter.ParseSinkNodeId(dump, "missing-node"));
        Assert.Null(PcAudioRouter.ParseSinkNodeId("not json", PcAudioRouter.SinkNodeName));
    }

    [Fact]
    public void ParsesPactlSinkInputIds()
    {
        const string sample = """
            84	57	72	PipeWire	float32le 2ch 48000Hz
            91	57	73	PipeWire	s16le 2ch 44100Hz
            badline	57	74
            """;
        Assert.Equal([84, 91], PcAudioRouter.ParsePactlSinkInputIds(sample));
        Assert.Empty(PcAudioRouter.ParsePactlSinkInputIds(""));
        Assert.Empty(PcAudioRouter.ParsePactlSinkInputIds(null));
    }

    [Fact]
    public void OutputRoutingRequiresListeningOptInAndMediaWidgetListenOption()
    {
        static JsonElement BoolOption(bool value) => JsonDocument.Parse(value ? "true" : "false").RootElement.Clone();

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

        // Off by default until both the desktop listening opt-in and the media widget's Listen option are enabled.
        Assert.False(PcAudioRouter.IsAllowed(cfg));

        if (OperatingSystem.IsLinux()) cfg.Controls.LinuxListening = true;
        else if (OperatingSystem.IsWindows()) cfg.Controls.AllowListening = true;

        // listen option absent -> still denied
        Assert.False(PcAudioRouter.IsAllowed(cfg));

        // listen option explicitly false -> still denied
        widget.Options["listen"] = BoolOption(false);
        Assert.False(PcAudioRouter.IsAllowed(cfg));

        // listen option true -> allowed on supported OSes when desktop listening opt-in is on
        widget.Options["listen"] = BoolOption(true);
        var expected = OperatingSystem.IsLinux() || OperatingSystem.IsWindows();
        Assert.Equal(expected, PcAudioRouter.IsAllowed(cfg));

        // Disabling the page turns routing off again.
        cfg.Pages[0].Enabled = false;
        Assert.False(PcAudioRouter.IsAllowed(cfg));
    }
}
