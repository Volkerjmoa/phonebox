using PhoneBox.Agent;
using Xunit;

/// <summary>A DDC/CI read that stopped the computer (blue screen 0x139 in win32kfull) is not made again after the restart.</summary>
public sealed class DdcGuardTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 11, 41, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ddc-guard-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = Start;
    private TimeSpan _uptime = TimeSpan.FromHours(2);

    public DdcGuardTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private DdcGuard Guard() => new(_dir, () => _now, () => _uptime);
    private string State => File.ReadAllText(Path.Combine(_dir, DdcGuard.StateName));
    private bool Off => File.Exists(Path.Combine(_dir, DdcGuard.OffName));

    // the agent's process ends in the middle of a call; Restart(true) also starts the computer again
    private void StopDuringCall(DdcGuard guard)
    {
        try { guard.Run<int>(() => throw new ProcessEnded(), 0); } catch (ProcessEnded) { }
        File.WriteAllText(Path.Combine(_dir, DdcGuard.StateName), "running " + _now.UtcTicks);
    }
    private void Restart(bool computer)
    {
        _now += TimeSpan.FromMinutes(1);
        _uptime = computer ? TimeSpan.FromSeconds(20) : _uptime + TimeSpan.FromMinutes(1);
    }
    private sealed class ProcessEnded : Exception;

    [Fact]
    public void ACallRunsAndLeavesTheStateIdle()
    {
        var guard = Guard();
        string? during = null;
        Assert.Equal(42, guard.Run(() => { during = State; return 42; }, -1));
        Assert.StartsWith("running ", during);
        Assert.Equal("idle", State);
        Assert.False(Off);
    }

    [Fact]
    public void AComputerRestartDuringACallTurnsDdcOff()
    {
        StopDuringCall(Guard());
        Restart(computer: true);

        var after = Guard();
        var ran = false;
        Assert.Equal(-1, after.Run(() => { ran = true; return 1; }, -1));
        Assert.False(ran);
        Assert.False(after.Allowed);
        Assert.True(Off);
        Assert.Equal("idle", State);

        // and it stays off at the starts after that
        Restart(computer: true);
        Assert.False(Guard().Allowed);
    }

    [Fact]
    public void TheAgentEndingDuringACallWithoutARestartIsNotACrash()
    {
        StopDuringCall(Guard());
        Restart(computer: false);

        var after = Guard();
        Assert.True(after.Allowed);
        Assert.False(Off);
        Assert.Equal("idle", State);
    }

    [Fact]
    public void ARestartAfterTheCallEndedIsNotACrash()
    {
        Guard().Run(() => 1, 0);
        Restart(computer: true);
        Assert.True(Guard().Allowed);
        Assert.False(Off);
    }

    [Fact]
    public void DeletingTheOffFileTurnsDdcBackOn()
    {
        StopDuringCall(Guard());
        Restart(computer: true);
        Assert.False(Guard().Allowed);

        File.Delete(Path.Combine(_dir, DdcGuard.OffName));
        Assert.True(Guard().Allowed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("running")]
    [InlineData("running soon")]
    [InlineData("running -5")]
    [InlineData("something else")]
    public void AnUnreadableStateDoesNotTurnDdcOff(string text)
    {
        File.WriteAllText(Path.Combine(_dir, DdcGuard.StateName), text);
        Restart(computer: true);
        Assert.True(Guard().Allowed);
        Assert.False(Off);
        Assert.Equal("idle", State);
    }

    [Fact]
    public void OverlappingCallsKeepTheStateRunningUntilTheLastEnds()
    {
        var guard = Guard();
        string? inner = null, between = null;
        guard.Run(() =>
        {
            guard.Run(() => 1, 0);
            between = State;
            return 1;
        }, 0);
        inner = State;
        Assert.StartsWith("running ", between);
        Assert.Equal("idle", inner);
    }
}
