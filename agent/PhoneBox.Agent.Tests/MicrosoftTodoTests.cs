using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using PhoneBox.Agent;
using Xunit;

public sealed class MicrosoftTodoTests : IDisposable
{
    // Recorded Graph results with every value replaced, plus synthetic identity responses.
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "todo-" + name + ".json"));
    private static readonly Guid Client = Guid.NewGuid();
    private const string Device = """{"user_code":"SHOW","device_code":"private-device","interval":5,"expires_in":900}""";
    private const string Token = """{"access_token":"private-access","refresh_token":"private-refresh","expires_in":3600,"scope":"Tasks.Read"}""";
    private readonly string path = Path.Combine(Path.GetTempPath(), "pb-test-" + Guid.NewGuid());
    private readonly IDataProtector protector = new EphemeralDataProtectionProvider().CreateProtector("todo-test");
    private readonly Clock clock = new();
    public void Dispose() => File.Delete(path);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2025, 1, 2, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Recorded(params string[] answers) : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri Uri, string? Body, string? Auth)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request.Method, request.RequestUri!, body, request.Headers.Authorization?.ToString()));
            var answer = answers[Calls.Count - 1];
            return new(answer.StartsWith("{\"error\"") ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
            {
                Content = new StringContent(answer, System.Text.Encoding.UTF8, "application/json")
            };
        }
    }

    private MicrosoftTodo Agent(Recorded handler) => new(path, protector, new HttpClient(handler), clock);
    private static JsonNode Json(IResult result) =>
        JsonSerializer.SerializeToNode(Assert.IsAssignableFrom<IValueHttpResult>(result).Value)!;
    private static int? Status(IResult result) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode;

    private async Task<Guid> Start(MicrosoftTodo agent)
    {
        var result = Json(await agent.Account("connect", Client, null, default));
        Assert.Equal("SHOW", (string?)result["userCode"]);
        Assert.DoesNotContain("private-", result.ToJsonString());
        return (Guid)result["attempt"]!;
    }

    private async Task SignIn(MicrosoftTodo agent)
    {
        var attempt = await Start(agent);
        clock.Now = clock.Now.AddSeconds(5);
        var result = Json(await agent.Account("poll", null, attempt, default));
        Assert.True((bool)result["connected"]!);
        Assert.DoesNotContain("private-", result.ToJsonString());
    }

    [Fact]
    public async Task DeviceFlowRespectsIntervalAttemptAndExpiry()
    {
        var handler = new Recorded(Device, """{"error":"authorization_pending"}""", """{"error":"slow_down"}""");
        using var agent = Agent(handler);
        var attempt = await Start(agent);
        Assert.Equal(400, Status(await agent.Account("poll", null, Guid.NewGuid(), default)));
        await agent.Account("poll", null, attempt, default);
        Assert.Single(handler.Calls);
        foreach (int interval in new[] { 5, 10 })
        {
            clock.Now = clock.Now.AddSeconds(5);
            Assert.Equal(interval, (int)Json(await agent.Account("poll", null, attempt, default))["interval"]!);
        }
        clock.Now = clock.Now.AddMinutes(16);
        Assert.Equal(400, Status(await agent.Account("poll", null, attempt, default)));
        Assert.Equal(3, handler.Calls.Count);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task OnlyReadsWhenRequestedAndNeverReturnsSecretsOrBodies()
    {
        var handler = new Recorded(Device, Token, Fixture("lists"), Fixture("tasks"));
        using var agent = Agent(handler);
        await SignIn(agent);
        Assert.DoesNotContain("private-", File.ReadAllText(path));
        Assert.Equal(404, Status(await agent.Panel(() => null, default)));
        Assert.Equal(2, handler.Calls.Count);
        Assert.Contains("scope=offline_access+Tasks.Read", handler.Calls[0].Body);
        Assert.DoesNotContain("ReadWrite", handler.Calls[0].Body);
        Assert.Contains("device_code=private-device", handler.Calls[1].Body);
        Assert.All(handler.Calls, call => Assert.Equal("login.microsoftonline.com", call.Uri.Host));
        foreach (var (view, count) in new[] { ("all", 2), ("completed", 1), ("today", 1), ("important", 1), ("planned", 1) })
        {
            var data = Json(await agent.Panel(() => view, default));
            var cards = data["snapshot"]!["cards"]!.AsArray();
            Assert.Equal(count, cards.Count);
            Assert.Equal("Inbox", (string?)cards[0]!["list"]);
            Assert.DoesNotContain("private", data.ToJsonString());
            Assert.DoesNotContain("id0", data.ToJsonString());
        }
        Assert.Equal(4, handler.Calls.Count);
        Assert.All(handler.Calls.Skip(2), call =>
        {
            Assert.Equal(HttpMethod.Get, call.Method);
            Assert.Equal("graph.microsoft.com", call.Uri.Host);
            Assert.DoesNotContain("private", call.Uri.AbsoluteUri);
            Assert.Equal("Bearer private-access", call.Auth);
        });
        await agent.Account("disconnect", null, null, default);
        Assert.False(File.Exists(path));
        Assert.False((bool)Json(await agent.Panel(() => "all", default))["enabled"]!);
        Assert.Equal(4, handler.Calls.Count);
    }

    [Fact]
    public async Task RestartUsesProtectedRefreshTokenOnlyOnDemandAndClearsRejectedGrant()
    {
        using (var agent = Agent(new Recorded(Device, Token))) await SignIn(agent);
        var handler = new Recorded("""{"error":"invalid_grant","error_description":"private-data"}""");
        using var restarted = Agent(handler);
        await restarted.Account("status", null, null, default);
        Assert.Empty(handler.Calls);
        var result = Json(await restarted.Panel(() => "all", default));
        Assert.False((bool)result["enabled"]!);
        Assert.DoesNotContain("private", result.ToJsonString());
        Assert.Contains("refresh_token=private-refresh", Assert.Single(handler.Calls).Body);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task PaginationAllowsEquivalentEncodingButNeverForwardsCredentialsOffSite()
    {
        const string page = """{"value":[],"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/todo/lists/list=/tasks?page=2"}""";
        var handler = new Recorded(Fixture("lists"), page, Fixture("tasks"));
        using var client = new HttpClient(handler);
        var tasks = await MicrosoftTodo.Read(client, "example", default);
        Assert.Equal(3, tasks.Length);
        Assert.Equal(new DateOnly(2025, 1, 2), tasks[0].Date);
        Assert.Equal("Plan <weekend>", tasks[0].Name);
        var bad = new Recorded(Fixture("lists"), page.Replace("graph.microsoft.com", "example.org"));
        using var other = new HttpClient(bad);
        await Assert.ThrowsAsync<InvalidDataException>(() => MicrosoftTodo.Read(other, "example", default));
        Assert.Equal(2, bad.Calls.Count);
    }

    [Fact]
    public void SourceIsScopedToEnabledBoardsAndNeverEnablesTrelloOpen()
    {
        var board = new WidgetConfig { Id = "tasks", Type = "trello" };
        board.Set("open", true);
        var page = new PageConfig { Id = "p", Widgets = [board] };
        var config = new AgentConfig { Pages = [page] };
        Assert.Null(MicrosoftTodo.View(config, null, "p/tasks"));
        Assert.True(TrelloMonitor.Wanted(config));
        Assert.True(TrelloMonitor.OpenAllowed(config, "p", "tasks"));
        board.Set("source", "todo");
        Assert.Equal("all", MicrosoftTodo.View(config, null, "p/tasks"));
        Assert.False(TrelloMonitor.Wanted(config));
        Assert.False(TrelloMonitor.OpenAllowed(config));
        Assert.False(TrelloMonitor.OpenAllowed(config, "p", "tasks"));
        page.Enabled = false;
        Assert.Null(MicrosoftTodo.View(config, null, "p/tasks"));
        Assert.True(Lan.AllowedOverLan("/api/todo"));
        Assert.False(Lan.AllowedOverLan("/api/todo-account/connect"));
        Assert.False(Lan.AllowedOverLan("/api/todo-account/poll"));
        Assert.False(Lan.AllowedOverLan("/api/todo-account/disconnect"));
    }
}
