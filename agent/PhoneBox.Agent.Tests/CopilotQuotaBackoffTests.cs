using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

public sealed class CopilotQuotaBackoffTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "copilot-monitor-" + Guid.NewGuid());
    private const long Now = 1_800_000_000_000;
    private const string Sample = """{"copilot_plan":"business","quota_reset_date":"2027-12-01","quota_snapshots":{"premium_interactions":{"entitlement":100,"percent_remaining":50}}}""";

    public CopilotQuotaBackoffTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact] public void HealthyRunsEveryThreeMinutes() => Assert.Equal(TimeSpan.FromMinutes(3), QuotaMonitor.CopilotDelay(true, 0, null));
    [Theory]
    [InlineData(1, 1)] [InlineData(2, 2)] [InlineData(3, 4)] [InlineData(4, 8)] [InlineData(5, 15)] [InlineData(40, 15)]
    public void BackOffCappedAtFifteenMinutes(int failures, int minutes) => Assert.Equal(TimeSpan.FromMinutes(minutes), QuotaMonitor.CopilotDelay(false, failures, null));
    [Fact] public void RetryAfterLongerThanBackoffWins() => Assert.Equal(TimeSpan.FromSeconds(235), QuotaMonitor.CopilotDelay(false, 1, TimeSpan.FromSeconds(230)));
    [Fact] public void HugeRetryAfterIsCapped() => Assert.Equal(TimeSpan.FromMinutes(15), QuotaMonitor.CopilotDelay(false, 1, TimeSpan.FromDays(2)));

    [Theory]
    [InlineData("quotas", true)] [InlineData("codexbar", true)] [InlineData("quotaring", true)] [InlineData("clock", true)]
    public async Task QuotaSnapshotIncludesCopilotWhenChosen(string type, bool enabled)
    {
        var (monitor, store, handler) = Setup(type, enabled);
        Assert.True(store.Get().ShowCopilotQuota());
        await monitor.CopilotTickAsync(Now, default);
        var quota = Assert.Single(monitor.Snapshot(Now), p => p.Id == "copilot");
        Assert.Equal(50, Assert.Single(quota.Limits).Percent);
        Assert.Equal(DateTimeOffset.Parse("2027-12-01T00:00:00Z").ToUnixTimeMilliseconds(), quota.Limits[0].ResetsAt);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task DisabledDoesNotPollOrClearLastReading()
    {
        var (monitor, store, handler) = Setup("quotas", true);
        await monitor.CopilotTickAsync(Now, default);
        Assert.Null(store.Save(Config("quotas", false).Replace("copilot", "claude")));
        await monitor.CopilotTickAsync(Now + 180_000, default);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(50, Assert.Single(Assert.Single(monitor.Snapshot(Now), p => p.Id == "copilot").Limits).Percent);
    }

    [Fact]
    public async Task FailuresKeepGoodLimitsButRefusalShowsReconnect()
    {
        var (monitor, _, handler) = Setup("quotas", true);
        await monitor.CopilotTickAsync(Now, default);
        handler.Status = HttpStatusCode.ServiceUnavailable;
        await monitor.CopilotTickAsync(Now + 180_000, default);
        var stale = Assert.Single(monitor.Snapshot(Now), p => p.Id == "copilot");
        Assert.Null(stale.Error);
        Assert.Equal(50, Assert.Single(stale.Limits).Percent);
        handler.Status = HttpStatusCode.Unauthorized;
        await monitor.CopilotTickAsync(Now + 240_000, default);
        Assert.Contains("Reconnectez", Assert.Single(monitor.Snapshot(Now), p => p.Id == "copilot").Error);
        handler.Status = HttpStatusCode.ServiceUnavailable;
        await monitor.CopilotTickAsync(Now + 360_000, default);
        var afterRefusal = Assert.Single(monitor.Snapshot(Now), p => p.Id == "copilot");
        Assert.Null(afterRefusal.Error);
        Assert.Equal(50, Assert.Single(afterRefusal.Limits).Percent);
    }

    [Fact]
    public async Task RetryAfterDelaysActualPolling()
    {
        var (monitor, _, handler) = Setup("quotas", true);
        handler.Status = HttpStatusCode.TooManyRequests;
        handler.Retry = TimeSpan.FromSeconds(230);
        var started = Environment.TickCount64;
        await monitor.CopilotTickAsync(Now, default);
        var elapsed = Environment.TickCount64 - started;
        await monitor.CopilotTickAsync(Now + 234_000, default);
        Assert.Equal(1, handler.Calls);
        await monitor.CopilotTickAsync(Now + 235_000 + elapsed, default);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task FailureBackoffGrowsAndResetsAfterSuccess()
    {
        var (monitor, _, handler) = Setup("quotas", true);
        handler.Status = HttpStatusCode.ServiceUnavailable;
        await monitor.CopilotTickAsync(Now, default);
        await monitor.CopilotTickAsync(Now + 59_999, default);
        Assert.Equal(1, handler.Calls);
        await monitor.CopilotTickAsync(Now + 60_000, default);
        await monitor.CopilotTickAsync(Now + 179_999, default);
        Assert.Equal(2, handler.Calls);
        handler.Status = HttpStatusCode.OK;
        await monitor.CopilotTickAsync(Now + 180_000, default);
        Assert.Equal(3, handler.Calls);
        handler.Status = HttpStatusCode.ServiceUnavailable;
        await monitor.CopilotTickAsync(Now + 360_000, default);
        await monitor.CopilotTickAsync(Now + 420_000, default);
        Assert.Equal(5, handler.Calls);
    }

    [Fact]
    public async Task CachedReadingSurvivesRestartAndNeverContainsToken()
    {
        var (monitor, store, handler) = Setup("quotas", true);
        await monitor.CopilotTickAsync(Now, default);
        var cache = Path.Combine(_dir, "cache.json");
        Assert.DoesNotContain("secret", File.ReadAllText(cache));
        handler.Status = HttpStatusCode.ServiceUnavailable;
        var restarted = new QuotaMonitor(store, NullLogger<QuotaMonitor>.Instance)
        {
            Copilot = new CopilotQuota { DataDbPath = Path.Combine(_dir, "data.db"), ConfigPath = Path.Combine(_dir, "config.json"), LastGoodPath = cache, HttpHandler = handler,
                ReadCredential = _ => null, ReadMacKeychain = _ => null }
        };
        await restarted.CopilotTickAsync(Now + 180_000, default);
        var reading = Assert.Single(restarted.Snapshot(Now), p => p.Id == "copilot");
        Assert.Null(reading.Error);
        Assert.Equal(50, Assert.Single(reading.Limits).Percent);
    }

    [Fact]
    public async Task MissingTokenShowsErrorWithoutRequest()
    {
        var (monitor, _, handler) = Setup("quotas", true);
        File.WriteAllText(Path.Combine(_dir, "config.json"), "{}");
        await monitor.CopilotTickAsync(Now, default);
        Assert.NotNull(Assert.Single(monitor.Snapshot(Now), p => p.Id == "copilot").Error);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task AccountSwitchRemovesPreviousQuotaFromSnapshotAndFailures(HttpStatusCode status)
    {
        var (monitor, _, handler) = Setup("quotas", true);
        await monitor.CopilotTickAsync(Now, default);
        Assert.Single(Assert.Single(monitor.Snapshot(Now), p => p.Id == "copilot").Limits);
        using (var c = new SqliteConnection($"Data Source={Path.Combine(_dir, "data.db")}"))
        {
            c.Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO accounts VALUES ('2','bob','github.com',1); UPDATE accounts SET is_default=0 WHERE id='1'"; cmd.ExecuteNonQuery();
        }
        var beforeTick = monitor.Snapshot(Now + 1).FirstOrDefault(p => p.Id == "copilot");
        Assert.True(beforeTick is null || beforeTick.Limits.Count == 0);
        File.WriteAllText(Path.Combine(_dir, "config.json"), """{"authTokens":{"https://github.com:bob":"synthetic-bob"}}""");
        handler.Status = status;
        await monitor.CopilotTickAsync(Now + 180_000, default);
        var after = Assert.Single(monitor.Snapshot(Now + 180_000), p => p.Id == "copilot");
        Assert.Empty(after.Limits);
        Assert.NotNull(after.Error);
        Assert.Equal(2, handler.Calls);
    }

    private static string Config(string type, bool enabled) => $$$"""{"pages":[{"id":"p","title":"P","enabled":true,"widgets":[{"id":"w","type":"{{{type}}}","enabled":{{{enabled.ToString().ToLowerInvariant()}}},"x":0,"y":0,"w":4,"h":4,"options":{"provider":"copilot","providers":["copilot"]}}]}]}""";

    private (QuotaMonitor, ConfigStore, Handler) Setup(string type, bool enabled)
    {
        var configPath = Path.Combine(_dir, "agent.json");
        File.WriteAllText(configPath, Config(type, enabled));
        var store = new ConfigStore(configPath);
        var db = Path.Combine(_dir, "data.db");
        using (var c = new SqliteConnection($"Data Source={db}"))
        {
            c.Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE accounts(id TEXT, login TEXT, host TEXT, is_default INTEGER); INSERT INTO accounts VALUES ('1','alice','github.com',1)";
            cmd.ExecuteNonQuery();
        }
        var credentials = Path.Combine(_dir, "config.json");
        File.WriteAllText(credentials, """{"authTokens":{"https://github.com:alice":"secret"}}""");
        var handler = new Handler();
        var reader = new CopilotQuota { DataDbPath = db, ConfigPath = credentials, LastGoodPath = Path.Combine(_dir, "cache.json"), HttpHandler = handler,
            ReadCredential = _ => null, ReadMacKeychain = _ => null };
        return (new QuotaMonitor(store, NullLogger<QuotaMonitor>.Instance) { Copilot = reader }, store, handler);
    }

    private sealed class Handler : HttpMessageHandler
    {
        public int Calls;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public TimeSpan? Retry;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var response = new HttpResponseMessage(Status) { Content = new StringContent(Sample) };
            if (Retry is { } retry) response.Headers.RetryAfter = new(retry);
            return Task.FromResult(response);
        }
    }
}
