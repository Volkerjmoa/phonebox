using Xunit;

public sealed class TestPortsTests
{
    [Fact]
    public async Task ConcurrentFixturesKeepDistinctBoundListeners()
    {
        var listeners = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(TestPorts.Listen)));
        try
        {
            Assert.Equal(16, listeners.Select(l => l.Prefixes.Single()).Distinct().Count());
            Assert.All(listeners, l => Assert.True(l.IsListening));
        }
        finally { foreach (var listener in listeners) listener.Close(); }
    }

    // #1653: a probe whose port was already issued stays open while picking, so reservations in a row never repeat a port
    [Fact]
    public void ManyReservationsInARowAreDistinct()
    {
        var ports = Enumerable.Range(0, 200).Select(_ => TestPorts.Reserve()).ToList();
        Assert.Equal(ports.Count, ports.Distinct().Count());
    }
}
