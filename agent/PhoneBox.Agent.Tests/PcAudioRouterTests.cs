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
    public void OutputRoutingRequiresListeningOptInAndEnabledMediaWidget()
    {
        var cfg = new AgentConfig
        {
            Pages =
            [
                new PageConfig
                {
                    Id = "home",
                    Enabled = true,
                    Widgets = [new WidgetConfig { Id = "m", Type = "media" }],
                },
            ],
        };
        // Off by default until the user explicitly turns on desktop PC audio listening.
        Assert.False(PcAudioRouter.IsAllowed(cfg));

        if (OperatingSystem.IsLinux()) cfg.Controls.LinuxListening = true;
        else if (OperatingSystem.IsWindows()) cfg.Controls.AllowListening = true;
        var expected = OperatingSystem.IsLinux() || OperatingSystem.IsWindows();
        Assert.Equal(expected, PcAudioRouter.IsAllowed(cfg));

        // Disabling the page or removing the media widget turns routing off again.
        cfg.Pages[0].Enabled = false;
        Assert.False(PcAudioRouter.IsAllowed(cfg));
    }
}
