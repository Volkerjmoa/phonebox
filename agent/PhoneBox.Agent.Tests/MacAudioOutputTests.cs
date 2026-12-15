using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

/// <summary>macOS Core Audio output enumeration and Control Deck selection.</summary>
public sealed class MacAudioOutputTests
{
    private static uint FourCC(string code) =>
        (uint)((code[0] << 24) | (code[1] << 16) | (code[2] << 8) | code[3]);

    private static PortableDeckNative CreateMacNative(
        AudioControl audio,
        Func<IReadOnlyList<MacAudioProbe.OutputDevice>>? macOutputs,
        Func<uint?>? macDefaultOutput = null,
        Func<uint, bool>? macSetDefaultOutput = null,
        PulseDeckAudio? pulse = null)
    {
        var media = new MediaMonitor(NullLogger<MediaMonitor>.Instance);
        return new PortableDeckNative(audio, media, _ => null, pulse: pulse,
            macOutputs: macOutputs,
            macDefaultOutput: macDefaultOutput,
            macSetDefaultOutput: macSetDefaultOutput);
    }

    [Theory]
    [InlineData("bltn", "builtin")]
    [InlineData("usb ", "usb")]
    [InlineData("blue", "bluetooth")]
    [InlineData("blea", "bluetooth")]
    [InlineData("virt", "virtual")]
    [InlineData("dprt", "displayport")]
    [InlineData("hdmi", "hdmi")]
    [InlineData("aggr", "aggregate")]
    [InlineData("airp", "airplay")]
    [InlineData("xxxx", "other")]
    [InlineData("????", "other")]
    public void TransportNameMapsCorrectly(string fourCc, string expected)
    {
        var code = FourCC(fourCc);
        Assert.Equal(expected, MacAudioProbe.TransportName(code));
    }

    [Fact]
    public void NonExistentDeviceFailsSetDefaultOutput()
    {
        Assert.False(MacAudioProbe.SetDefaultOutput(0xFFFFFFF0));
    }

    [Fact]
    public void AudioListsMacOutputsWithDefaultFlagAndSnapshot()
    {
        var audio = new AudioControl(() => new AudioSnapshot(42, true, true));
        Assert.NotNull(audio.Current());
        IReadOnlyList<MacAudioProbe.OutputDevice> outputs =
        [
            new(7, "MacBook Pro Speakers", "builtin"),
            new(12, "External Headphones", "builtin"),
        ];
        using var native = CreateMacNative(audio, () => outputs, () => 7u);

        var deck = native.Audio();
        Assert.True(deck.Available);
        Assert.Null(deck.Error);
        Assert.Empty(deck.Sessions);
        Assert.Equal(2, deck.Devices.Count);

        Assert.Equal(new DeckDevice("mac:7", "MacBook Pro Speakers", "output", true, 42, true, 0, 1, true), deck.Devices[0]);
        Assert.Equal(new DeckDevice("mac:12", "External Headphones", "output", false, 0, false, 0, 1, false), deck.Devices[1]);
    }

    [Fact]
    public void AudioFallsBackToSyntheticDefaultWhenMacOutputsEmpty()
    {
        var audio = new AudioControl(() => new AudioSnapshot(35, false, true));
        Assert.NotNull(audio.Current());
        using var native = CreateMacNative(audio, () => [], () => 7u);

        var deck = native.Audio();
        Assert.True(deck.Available);
        var device = Assert.Single(deck.Devices);
        Assert.Equal(new DeckDevice("default", "System output", "output", true, 35, false, 0, 1, true), device);
    }

    [Fact]
    public void AudioFallsBackToSyntheticDefaultWhenMacOutputsThrows()
    {
        var audio = new AudioControl(() => new AudioSnapshot(50, true, false));
        Assert.NotNull(audio.Current());
        using var native = CreateMacNative(audio, () => throw new InvalidOperationException("probe failed"), () => 7u);

        var deck = native.Audio();
        Assert.True(deck.Available);
        var device = Assert.Single(deck.Devices);
        Assert.Equal(new DeckDevice("default", "System output", "output", true, 50, true, 0, 1, false), device);
    }

    [Fact]
    public void DefaultDeviceSwitchesListedMacOutput()
    {
        var audio = new AudioControl(() => new AudioSnapshot(50, false));
        uint? switchedTo = null;
        var nextResult = true;
        IReadOnlyList<MacAudioProbe.OutputDevice> outputs =
        [
            new(7, "MacBook Pro Speakers", "builtin"),
            new(12, "External Headphones", "builtin"),
        ];
        using var native = CreateMacNative(audio, () => outputs, () => 12u, id =>
        {
            switchedTo = id;
            return nextResult;
        });

        Assert.True(native.DefaultDevice("mac:7"));
        Assert.Equal(7u, switchedTo);

        nextResult = false;
        Assert.False(native.DefaultDevice("mac:7", role: 1));
    }

    [Fact]
    public void DefaultDeviceRejectsUnlistedMacId()
    {
        var audio = new AudioControl(() => new AudioSnapshot(50, false));
        var called = false;
        IReadOnlyList<MacAudioProbe.OutputDevice> outputs = [new(7, "MacBook Pro Speakers", "builtin")];
        using var native = CreateMacNative(audio, () => outputs, () => 7u, _ => { called = true; return true; });

        Assert.False(native.DefaultDevice("mac:99"));
        Assert.False(called);
    }

    [Theory]
    [InlineData("mac:abc")]
    [InlineData("mac:")]
    [InlineData("mac:-1")]
    [InlineData("mac: 7")]
    [InlineData("default")]
    [InlineData("alsa_output.0")]
    public void DefaultDeviceRejectsInvalidMacId(string id)
    {
        var audio = new AudioControl(() => new AudioSnapshot(50, false));
        var called = false;
        IReadOnlyList<MacAudioProbe.OutputDevice> outputs = [new(7, "MacBook Pro Speakers", "builtin")];
        using var native = CreateMacNative(audio, () => outputs, () => 7u, _ => { called = true; return true; });

        Assert.False(native.DefaultDevice(id));
        Assert.False(called);
    }

    [Fact]
    public void DeviceControlsDefaultMacOutputAndRejectsNonDefault()
    {
        int? setVolume = null;
        var muteToggled = false;
        var audio = new AudioControl(
            () => new AudioSnapshot(30, false, true),
            v => { setVolume = v; return v; },
            () => { muteToggled = true; return true; });
        IReadOnlyList<MacAudioProbe.OutputDevice> outputs =
        [
            new(7, "MacBook Pro Speakers", "builtin"),
            new(12, "External Headphones", "builtin"),
        ];
        using var native = CreateMacNative(audio, () => outputs, () => 7u);

        Assert.False(native.Device("mac:12", 65, null));
        Assert.Null(setVolume);
        Assert.False(muteToggled);

        Assert.True(native.Device("mac:7", 65, true));
        Assert.Equal(65, setVolume);
        Assert.True(muteToggled);

        Assert.False(native.Device("mac:7", 65, null, channel: 0));
    }

    [Fact]
    public void PulseBackendTakesPrecedenceOverMacCallbacks()
    {
        var pulse = new PulseDeckAudio(_ => null);
        var audio = new AudioControl(() => new AudioSnapshot(25, false, true));
        Assert.NotNull(audio.Current());
        var macCalled = false;
        using var native = CreateMacNative(audio, () => { macCalled = true; return [new(7, "Speakers", "builtin")]; },
            () => 7u, _ => { macCalled = true; return true; }, pulse: pulse);

        var deck = native.Audio();
        Assert.Equal("default", Assert.Single(deck.Devices).Id);
        Assert.False(native.DefaultDevice("mac:7"));
        Assert.False(macCalled);
    }
}
