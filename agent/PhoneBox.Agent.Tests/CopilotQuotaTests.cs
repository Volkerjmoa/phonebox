using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhoneBox.Agent;
using Xunit;

public sealed class CopilotQuotaTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "phonebox-copilot-" + Guid.NewGuid());
    private static readonly CopilotAccount Account = new("2", "alice", "github.com", true);
    private const string Sample = """
        {"copilot_plan":"business","quota_reset_date":"2027-01-01","quota_snapshots":{
          "premium_interactions":{"entitlement":16600,"remaining":8289,"percent_remaining":49.9,"credits_used":8310,"overage_permitted":true,"overage_count":0},
          "chat":{"unlimited":true,"percent_remaining":100},"completions":{"unlimited":true,"percent_remaining":100}}}
        """;

    public CopilotQuotaTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void ParseBusinessSample()
    {
        var result = CopilotQuota.Parse(Sample, Account, 123)!;
        Assert.Equal("copilot", result.Id);
        Assert.Equal("GitHub Copilot", result.Name);
        Assert.Equal("Business", result.Plan);
        Assert.Contains("8310 / 16600", result.Extra);
        var limit = Assert.Single(result.Limits);
        Assert.Equal("Requêtes premium", limit.Label);
        Assert.Equal(50.1, limit.Percent, 5);
        Assert.Equal(DateTimeOffset.Parse("2027-01-01T00:00:00Z").ToUnixTimeMilliseconds(), limit.ResetsAt);
        Assert.Equal("normal", limit.Severity);
    }

    [Fact]
    public void UnlimitedPremiumGivesNoPercentLimit() => Assert.Empty(CopilotQuota.Parse(
        """{"quota_snapshots":{"premium_interactions":{"unlimited":true,"percent_remaining":99}}}""", Account, 1)!.Limits);

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void OverageOnlyMentionedWhenPermittedAndUsed(bool permitted, bool expected)
    {
        var json = JsonSerializer.Serialize(new { quota_snapshots = new { premium_interactions = new { entitlement = 100, percent_remaining = 5, overage_permitted = permitted, overage_count = 2 } } });
        Assert.Equal(expected, CopilotQuota.Parse(json, Account, 1)!.Extra?.Contains("dépassement") == true);
    }

    [Fact]
    public void FiniteChatQuotaIsListed()
    {
        var result = CopilotQuota.Parse("""{"quota_snapshots":{"chat":{"entitlement":100,"percent_remaining":80}}}""", Account, 1)!;
        var limit = Assert.Single(result.Limits);
        Assert.Equal("Chat", limit.Label);
        Assert.Equal(20, limit.Percent);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"quota_snapshots\":{}}")]
    public void InvalidJsonOrMissingDataReturnsNull(string json) => Assert.Null(CopilotQuota.Parse(json, Account, 1));

    [Theory]
    [InlineData(4, "critical")]
    [InlineData(16, "warning")]
    [InlineData(50, "normal")]
    public void CriticalAndWarningSeverity(int remaining, string severity)
    {
        var json = JsonSerializer.Serialize(new { quota_snapshots = new { premium_interactions = new { entitlement = 100, percent_remaining = remaining } } });
        Assert.Equal(severity, Assert.Single(CopilotQuota.Parse(json, Account, 1)!.Limits).Severity);
    }

    [Fact]
    public void DecodeUtf16LeBlob() => Assert.Equal("abc", CopilotQuota.DecodeCredentialBlob(Encoding.Unicode.GetBytes("\uFEFFabc \0")));

    [Fact]
    public void ReadsDefaultAccountFirstAndHandlesMissingTable()
    {
        var db = CreateAccounts();
        Assert.Equal(new[] { "2", "1" }, CopilotQuota.ReadAccounts(db).Select(a => a.Id));
        Assert.Empty(CopilotQuota.ReadAccounts(Path.Combine(_dir, "missing.db")));
        var empty = Path.Combine(_dir, "empty.db");
        using (var connection = new SqliteConnection($"Data Source={empty}")) connection.Open();
        Assert.Empty(CopilotQuota.ReadAccounts(empty));
    }

    [Fact]
    public void TokensFromConfigIgnoresCommentsAndOrdersCandidates()
    {
        var json = """
            {
              // comment
              "authTokens": {"https://github.com:alice:github":"second", "https://github.com:alice":"first", "https://github.com:bob":"other"}
            }
            """;
        Assert.Equal(new[] { "first", "second" }, CopilotQuota.TokensFromConfig(json, Account));
    }

    [Fact]
    public void TokensFromConfigRejectsInvalidJson() => Assert.Empty(CopilotQuota.TokensFromConfig("{", Account));

    [Fact]
    public void EnterpriseTokensAreDeduplicatedAndScopedToAccount()
    {
        var account = new CopilotAccount("id", "alice", "ghe.example", true);
        var json = """{"authTokens":{"https://ghe.example:alice":"same","https://ghe.example:alice:github":"same","https://ghe.example:bob":"wrong"}}""";
        Assert.Equal(new[] { "same" }, CopilotQuota.TokensFromConfig(json, account));
    }

    [Fact]
    public void CredentialTargetsOnlySelectedAccount() => Assert.Equal(
        new[] { "2.github-copilot-app", "3.github-copilot-app" }, CopilotQuota.CredentialTargets(Account,
            [new("1", "bob", "github.com", false), Account, new("3", "ALICE", "GITHUB.COM", false), new("4", "alice", "other.example", false)]));

    [Fact]
    public async Task RejectedDefaultAccountNeverUsesAnotherAccountCredential()
    {
        var quota = NewQuota(new Handler(req => req.Headers.Authorization!.Parameter == "alice-token"
            ? new(HttpStatusCode.Unauthorized) : new(HttpStatusCode.OK) { Content = new StringContent(Sample) }),
            target => target.StartsWith("2.") ? "alice-token" : "bob-token");
        File.WriteAllText(quota.ConfigPath, "{}");
        var result = await quota.TickAsync(1000, CancellationToken.None);
        Assert.Equal("Reconnectez GitHub Copilot", result!.Error);
        Assert.Empty(result.Limits);
    }

    [Fact]
    public async Task KeychainLookupUsesSelectedLogin()
    {
        string? login = null;
        var db = CreateAccounts();
        var quota = new CopilotQuota { DataDbPath = db, ConfigPath = Path.Combine(_dir, "missing.json"), LastGoodPath = Path.Combine(_dir, "cache.json"),
            ReadCredential = _ => null, ReadMacKeychain = account => { login = account; return null; } };
        await quota.TickAsync(1000, CancellationToken.None);
        Assert.Equal("alice", login);
    }

    [Fact]
    public void EndpointForPublicAndEnterpriseHosts()
    {
        Assert.Equal("https://api.github.com/copilot_internal/user", CopilotQuota.EndpointFor("github.com"));
        Assert.Equal("https://api.ghe.example/copilot_internal/user", CopilotQuota.EndpointFor("ghe.example"));
    }

    [Fact]
    public async Task TickTriesTokensAndCachesOnlyParsedQuota()
    {
        var seen = new List<string?>();
        var handler = new Handler(req =>
        {
            Assert.Equal("https://api.github.com/copilot_internal/user", req.RequestUri!.ToString());
            Assert.Equal("token", req.Headers.Authorization!.Scheme);
            Assert.Equal("application/json", req.Headers.Accept.Single().MediaType);
            Assert.Equal("vscode/1.96.2", req.Headers.GetValues("Editor-Version").Single());
            Assert.Equal("copilot-chat/0.26.7", req.Headers.GetValues("Editor-Plugin-Version").Single());
            Assert.Equal("GitHubCopilotChat/0.26.7", req.Headers.UserAgent.ToString());
            Assert.Equal("2025-04-01", req.Headers.GetValues("X-Github-Api-Version").Single());
            seen.Add(req.Headers.Authorization.Parameter);
            return seen.Count == 1 ? new(HttpStatusCode.Unauthorized) : new(HttpStatusCode.OK) { Content = new StringContent(Sample) };
        });
        var quota = NewQuota(handler);
        var result = await quota.TickAsync(1000, CancellationToken.None);
        Assert.Null(result!.Error);
        Assert.Equal(new[] { "secret-one", "secret-two" }, seen);
        var cache = File.ReadAllText(quota.LastGoodPath);
        Assert.DoesNotContain("secret", cache);
        using var doc = JsonDocument.Parse(cache);
        Assert.Equal("copilot", doc.RootElement.GetProperty("provider").GetProperty("id").GetString());
        Assert.Equal("alice", doc.RootElement.GetProperty("account").GetProperty("login").GetString());
    }

    [Theory]
    [InlineData("\r")]
    [InlineData("\n")]
    public async Task MalformedFirstTokenDoesNotBlockValidFallback(string separator)
    {
        var malformed = "bad-secret" + separator + "injected";
        const string valid = "valid-secret";
        var seen = new List<string?>();
        var quota = NewQuota(new Handler(req =>
        {
            seen.Add(req.Headers.Authorization!.Parameter);
            return new(HttpStatusCode.OK) { Content = new StringContent(Sample) };
        }));
        File.WriteAllText(quota.ConfigPath, JsonSerializer.Serialize(new
        {
            authTokens = new Dictionary<string, string> { ["https://github.com:alice"] = malformed, ["https://github.com:alice:github"] = valid }
        }));

        var result = await quota.TickAsync(1000, CancellationToken.None);
        Assert.Null(result!.Error);
        Assert.Equal(new[] { valid }, seen);
        var cache = File.ReadAllText(quota.LastGoodPath);
        foreach (var secret in new[] { malformed, valid, "bad-secret", "injected" })
        {
            Assert.DoesNotContain(secret, result.Error ?? "");
            Assert.DoesNotContain(secret, cache);
        }
    }

    [Fact]
    public async Task UnreadableResponseKeepsLastGoodCache()
    {
        var calls = 0;
        var quota = NewQuota(new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent(++calls == 1 ? Sample : "{") }));
        var first = await quota.TickAsync(1000, CancellationToken.None);
        var cache = File.ReadAllText(quota.LastGoodPath);
        var second = await quota.TickAsync(181001, CancellationToken.None);
        Assert.NotNull(second!.Error);
        Assert.Equal(first!.Limits, second.Limits);
        Assert.Equal(cache, File.ReadAllText(quota.LastGoodPath));
    }

    [Fact]
    public async Task RateLimitBacksOffAndHonorsRetryAfter()
    {
        var calls = 0;
        var quota = NewQuota(new Handler(_ => { calls++; var res = new HttpResponseMessage(HttpStatusCode.TooManyRequests); res.Headers.RetryAfter = new(TimeSpan.FromMinutes(5)); return res; }));
        await quota.TickAsync(1000, CancellationToken.None);
        await quota.TickAsync(300000, CancellationToken.None);
        Assert.Equal(1, calls);
        await quota.TickAsync(301001, CancellationToken.None);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RefusedTokensShowReconnectAndDoNotRetryBeforeNextCycle()
    {
        var calls = 0;
        var quota = NewQuota(new Handler(_ => { calls++; return new(HttpStatusCode.Forbidden); }));
        var result = await quota.TickAsync(1000, CancellationToken.None);
        Assert.Equal("Reconnectez GitHub Copilot", result!.Error);
        await quota.TickAsync(1001, CancellationToken.None);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RestoresLastGoodCacheOnFailure()
    {
        var quota = NewQuota(new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent(Sample) }));
        await quota.TickAsync(1000, CancellationToken.None);
        var next = new CopilotQuota { DataDbPath = quota.DataDbPath, ConfigPath = quota.ConfigPath, LastGoodPath = quota.LastGoodPath,
            HttpHandler = new Handler(_ => new(HttpStatusCode.Forbidden)), ReadCredential = _ => null, ReadMacKeychain = _ => null };
        var result = await next.TickAsync(2000, CancellationToken.None);
        Assert.Equal("Reconnectez GitHub Copilot", result!.Error);
        Assert.Equal(50.1, Assert.Single(result.Limits).Percent, 5);
    }

    [Theory]
    [InlineData("id", "UPDATE accounts SET is_default = CASE WHEN id='1' THEN 1 ELSE 0 END")]
    [InlineData("login", "UPDATE accounts SET login='bob' WHERE id='2'")]
    [InlineData("host", "UPDATE accounts SET host='example.com' WHERE id='2'")]
    public async Task ChangedAccountCannotUseLastGoodQuota(string _, string update)
    {
        var calls = 0;
        var quota = NewQuota(new Handler(_ => new(++calls == 1 ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable) { Content = new StringContent(Sample) }), _ => "fixture-token");
        Assert.Single((await quota.TickAsync(1000, default))!.Limits);
        using (var c = new SqliteConnection($"Data Source={quota.DataDbPath}"))
        {
            c.Open(); using var cmd = c.CreateCommand(); cmd.CommandText = update; cmd.ExecuteNonQuery();
        }
        var current = await quota.TickAsync(1001, default);
        Assert.Empty(current!.Limits);
        Assert.NotNull(current.Error);
        Assert.Equal(2, calls);
        var restarted = new CopilotQuota { DataDbPath = quota.DataDbPath, ConfigPath = quota.ConfigPath, LastGoodPath = quota.LastGoodPath,
            ReadCredential = _ => null, ReadMacKeychain = _ => null };
        Assert.Null(restarted.LoadCache());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("{\"id\":\"copilot\",\"updatedAt\":1}")]
    [InlineData("{\"account\":null,\"provider\":{\"id\":\"copilot\",\"updatedAt\":1}}")]
    public void InvalidOrLegacyCacheIsIgnored(string json)
    {
        var quota = NewQuota(new Handler(_ => new(HttpStatusCode.ServiceUnavailable)));
        File.WriteAllText(quota.LastGoodPath, json);
        Assert.Null(quota.LoadCache());
    }

    [Theory]
    [InlineData("github.com@evil.example")]
    [InlineData("github.com/path")]
    [InlineData("github.com:443")]
    public void RejectsInvalidHosts(string host) => Assert.Throws<ArgumentException>(() => CopilotQuota.EndpointFor(host));

    [Fact]
    public void ConfigDefaultsAndJsonNames()
    {
        var config = new AgentConfig();
        Assert.True(config.Copilot.WatchWsl);
        Assert.False(config.Copilot.ShareSessionTitles);
        var json = JsonSerializer.Serialize(config);
        Assert.Contains("\"copilot\":{\"watchWsl\":true,\"shareSessionTitles\":false}", json);
        config.Copilot = null!;
        Assert.True(ConfigStore.Normalize(config).Copilot.WatchWsl);
    }

    private string CreateAccounts()
    {
        var path = Path.Combine(_dir, "data.db");
        using var c = new SqliteConnection($"Data Source={path}"); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "CREATE TABLE accounts(id TEXT, login TEXT, host TEXT, is_default INTEGER); INSERT INTO accounts VALUES ('1','bob','github.com',0),('2','alice','github.com',1)";
        cmd.ExecuteNonQuery();
        return path;
    }

    private CopilotQuota NewQuota(HttpMessageHandler handler, Func<string, string?>? credential = null)
    {
        var config = Path.Combine(_dir, "config.json");
        File.WriteAllText(config, """{"authTokens":{"https://github.com:alice":"secret-one","https://github.com:alice:github":"secret-two"}}""");
        return new CopilotQuota { DataDbPath = CreateAccounts(), ConfigPath = config, LastGoodPath = Path.Combine(_dir, "cache.json"), HttpHandler = handler,
            ReadCredential = credential ?? (_ => null), ReadMacKeychain = _ => null };
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
