using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>#2139: one read of the phone's state that never returns must not stop the state, nor every stream after it.</summary>
public sealed class StatePartsTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task APartThatDoesNotReturnIsLeftOutOfLaterReadsUntilItDoes()
    {
        var part = "test-" + Guid.NewGuid().ToString("N");
        using var release = new ManualResetEventSlim();
        var stuck = Task.Factory.StartNew(() => StateParts.Read(part, () => { release.Wait(); return "late"; }, 200), TaskCreationOptions.LongRunning);
        await WaitUntil(() => StateParts.Reading().Contains(part));

        // still inside the limit: a second read is not left out (it is not stuck yet, only slow)
        Assert.Equal("fresh", StateParts.Read(part, () => "fresh", 200));
        await Task.Delay(300);
        // past the limit: left out at once, without calling into what is stuck
        var called = false;
        Assert.Null(StateParts.Read(part, () => { called = true; return "fresh"; }, 200));
        Assert.False(called);
        // another part is not affected
        Assert.Equal("other", StateParts.Read(part + "-other", () => "other", 200));

        release.Set();
        Assert.Equal("late", await stuck);
        Assert.Equal("fresh", StateParts.Read(part, () => "fresh", 200)); // back once it returned
    }

    [Fact]
    public async Task AStuckBuildHoldsNoStreamBack()
    {
        using var release = new ManualResetEventSlim();
        var builds = 0;
        var cache = new StateFrameCache(() =>
        {
            var n = Interlocked.Increment(ref builds);
            if (n == 2) release.Wait(); // the second build hangs, as a read inside State() did
            return new { n };
        }, Web, maxAgeMs: 100_000, stuckMs: 300);
        Assert.Contains("\"n\":1", cache.Get(1, signal: 1));

        // something changed (signal 2): a build starts and hangs
        var hung = Task.Factory.StartNew(() => cache.Get(1, signal: 2), TaskCreationOptions.LongRunning);
        await WaitUntil(() => Volatile.Read(ref builds) == 2);

        // a stream asking meanwhile gets the last frame at once instead of waiting on the hung build
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Contains("\"n\":1", cache.Get(1, signal: 3));
        Assert.True(watch.ElapsedMilliseconds < 200, $"{watch.ElapsedMilliseconds} ms");
        Assert.Equal(2, Volatile.Read(ref builds));

        // once the hung build counts as stuck, the next caller builds again, and its frame is the one served
        await Task.Delay(400);
        Assert.Contains("\"n\":3", cache.Get(1, signal: 3));
        Assert.Contains("\"n\":3", cache.Get(1, signal: 3));
        Assert.Equal(3, Volatile.Read(ref builds));

        // the hung build returns later: its older frame is not published over the newer one
        release.Set();
        Assert.Contains("\"n\":2", await hung);
        Assert.Contains("\"n\":3", cache.Get(1, signal: 3));
    }

    [Fact]
    public async Task AFrameForANewerEventWaitsForTheBuildOnlyUntilItIsStuck()
    {
        using var release = new ManualResetEventSlim();
        var builds = 0;
        var cache = new StateFrameCache(() =>
        {
            if (Interlocked.Increment(ref builds) == 2) release.Wait();
            return new { n = builds };
        }, Web, maxAgeMs: 0, stuckMs: 300);
        cache.Get(1);
        var hung = Task.Factory.StartNew(() => cache.Get(1), TaskCreationOptions.LongRunning);
        await WaitUntil(() => Volatile.Read(ref builds) == 2);

        // an event was emitted: the last frame carries an older counter, so it waits, but only until the build is stuck
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var frame = await Task.Run(() => cache.Get(2));
        Assert.InRange(watch.ElapsedMilliseconds, 100, 5000);
        Assert.Contains("\"n\":3", frame);
        release.Set();
        await hung;
    }

    private static async Task WaitUntil(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }
}
