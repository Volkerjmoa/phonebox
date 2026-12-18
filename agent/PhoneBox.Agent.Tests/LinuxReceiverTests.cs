using PhoneBox.Agent;
using Xunit;
using static PhoneBox.Agent.LinuxReceivers;
using static PhoneBox.Agent.LinuxReceivers.Model;

public sealed class LinuxReceiverTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void VxeChecksCommandAndChecksum()
    {
        Assert.Equal(0x49, Request(Vxe, false)[16]);
        byte[] data = [8, 4, 0, 0, 0, 4, 60, 0, 0, 0, 0, 0, 0, 0, 0, 0, 9];
        Assert.Equal(60, Decode(Vxe, false, data));
        Assert.Null(Decode(Vxe, true, data));
        data[6]++;
        Assert.Null(Decode(Vxe, false, data));
    }

    [Fact]
    public void AulaRejectsEmptyAndCorruptReplies()
    {
        var data = Request(Aula, false);
        Assert.Equal(0x5e, data[19]);
        Assert.Null(Decode(Aula, false, data));
        data[4] = 1;
        data[5] = 82;
        data[19] = 0xb1;
        Assert.Equal(82, Decode(Aula, false, data));
        data[19]++;
        Assert.Null(Decode(Aula, false, data));
    }

    [Fact]
    public void CycloneIgnoresEventsAndInvalidLevels()
    {
        var data = new byte[64];
        data[0] = 0x10;
        Assert.Null(Decode(Cyclone, false, data));
        data[0] = 0x12;
        data[36] = 100;
        Assert.Equal(100, Decode(Cyclone, false, data));
        Assert.Null(Decode(Cyclone, false, data[..36]));
        data[36]++;
        Assert.Null(Decode(Cyclone, false, data));
    }

    [Fact]
    public void ConnectedReceivers()
    {
        if (Environment.GetEnvironmentVariable("PHONEBOX_TEST_RECEIVERS") != "1") return;
        var devices = new List<DeviceBattery>();
        Scan(devices);
        foreach (var device in devices) output.WriteLine(device.ToString());
        Assert.NotEmpty(devices);
    }
}
