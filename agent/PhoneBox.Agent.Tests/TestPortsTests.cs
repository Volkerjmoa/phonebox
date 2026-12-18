using Xunit;

// #1653: a probe whose port was already issued stays open while picking, so reservations in a row never repeat a port
public class TestPortsTests
{
    [Fact]
    public void ManyReservationsInARowAreDistinct()
    {
        var ports = Enumerable.Range(0, 200).Select(_ => TestPorts.Reserve()).ToList();
        Assert.Equal(ports.Count, ports.Distinct().Count());
    }
}
