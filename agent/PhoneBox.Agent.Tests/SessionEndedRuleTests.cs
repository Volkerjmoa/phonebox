using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using System.Text.Json;
using Xunit;

/// <summary>The "a session's turn ended" condition: it holds on the edge — only a
/// session that was busy and then reached a terminal state — never on first sight,
/// once per state, and a state that is not an end says nothing. The Match lists the
/// states to react to (an empty one means failed), the rule's detail is the session's
/// display name only, and the condition works for any tool that reports the states.</summary>
public sealed class SessionEndedRuleTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"phonebox-ended-{Guid.NewGuid():N}");
    private readonly ConfigStore _cfg;
    private readonly PushStore _push;
    private readonly SessionMonitor _sessions;
    private readonly RuleEngine _engine;

    public SessionEndedRuleTests()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "config.json");
        File.WriteAllText(path, "{}");
        _cfg = new ConfigStore(path);
        _push = new PushStore(NullLogger<PushStore>.Instance, Path.Combine(_dir, "push.json"));
        _sessions = new SessionMonitor(NullLogger<SessionMonitor>.Instance, _cfg);
        _engine = new RuleEngine(_cfg, _push, _sessions, new MediaMonitor(NullLogger<MediaMonitor>.Instance),
            new SystemMonitor(NullLogger<SystemMonitor>.Instance), new PrivacyMonitor(NullLogger<PrivacyMonitor>.Instance),
            new CalendarMonitor(_cfg, NullLogger<CalendarMonitor>.Instance), new ObsMonitor(_cfg, NullLogger<ObsMonitor>.Instance),
            new QuotaMonitor(NullLogger<QuotaMonitor>.Instance), new GitHubMonitor(NullLogger<GitHubMonitor>.Instance),
            new BatteryMonitor(NullLogger<BatteryMonitor>.Instance), new PingMonitor(), new AudioControl(),
            NullLogger<RuleEngine>.Instance);
        _engine.StartedAtMs = 0; // the tests do not wait out a start-up grace
    }

    private AgentSession Row(string id, string status, string name = "Quarterly report", string tool = "workbuddy") =>
        new(Id: id, Tool: tool, Name: name, Project: name, Status: status,
            WaitingFor: null, Since: 0, StartedAt: 0, UntitledName: name);

    /// <summary>A row whose display name never resolved: what its title-bearing fields
    /// carry is never spoken, so this is the privacy edge itself.</summary>
    private AgentSession UnnamedRow(string id, string status, string project) =>
        new(Id: id, Tool: "workbuddy", Name: project, Project: project, Status: status,
            WaitingFor: null, Since: 0, StartedAt: 0, UntitledName: null);

    private void Rule(string when, string match) =>
        // one save carries both: the rows switch (the monitor hides WorkBuddy rows while it
        // is off) and the rule — Save replaces the file, so a second save would drop the first
        Assert.Null(_cfg.Save($$"""
            {"workBuddy":{"sessions":true},"rules":[{"id":"r1","name":"ended","when":"{{when}}","match":"{{match}}","then":"push","key":"wbhit","pushValue":"{detail}","cooldownMin":0}]}
            """));

    /// <summary>Runs one pass and returns the push values written (empty: the condition never held).
    /// The clock moves 5 s per pass: the engine's 4 s release must pass between two ends, the way
    /// a real run's seconds do.</summary>
    private List<string?> Pass(params AgentSession[] rows)
    {
        var seq = _push.Seq;
        _sessions.Sessions = rows;
        _engine.Evaluate();
        _ticks += 5_000;
        _engine.Ticks = () => _ticks;
        // a released rule's removal event carries item: null — only a real write names a value
        return _push.Since(seq).Where(e => e.Kind == "push" && e.Data is not null
                && e.Data!.Value.ValueKind == JsonValueKind.Object)
            .Select(e => e.Data!.Value.GetProperty("item"))
            .Where(item => item.ValueKind == JsonValueKind.Object)
            .Select(item => item.GetProperty("data").GetString()).ToList();
    }

    private long _ticks = 1_000_000;

    [Fact]
    public void TheTriggerIsKnownAndSaved()
    {
        Assert.Contains("session-ended", RuleConfig.Triggers);
        var path = Path.Combine(_dir, "saved.json");
        File.WriteAllText(path, """{ "rules": [ { "when": "session-ended", "then": "notify" } ] }""");
        var rules = new ConfigStore(path).Get().Rules;
        Assert.Single(rules); // not dropped as an unknown trigger
        Assert.Equal("session-ended", rules[0].When);
    }

    [Fact]
    public void AnEmptyMatchMeansFailed()
    {
        Rule("session-ended", "");
        // busy → completed is an end, but the completed one is not what an empty Match wants
        Assert.Equal([], Pass(Row("s:1", "busy")));
        Assert.Equal([], Pass(Row("s:1", "completed")));          // empty Match: failed only
        Assert.Equal([], Pass(Row("s:1", "busy")));
        Assert.Equal([], Pass(Row("s:1", "stopped")));
        Assert.Equal([], Pass(Row("s:1", "busy")));
        Assert.Equal(["Quarterly report failed"], Pass(Row("s:1", "failed")));
    }

    [Fact]
    public void TheMatchListsTheStatesToReactTo()
    {
        Rule("session-ended", "completed|stopped");
        Assert.Equal([], Pass(Row("s:2", "busy")));
        Assert.Equal([], Pass(Row("s:2", "failed")));
        Assert.Equal([], Pass(Row("s:2", "busy")));
        Assert.Equal(["Quarterly report completed"], Pass(Row("s:2", "completed")));
        Assert.Equal([], Pass(Row("s:2", "completed")));          // once per state
        Assert.Equal([], Pass(Row("s:2", "busy")));
        Assert.Equal(["Quarterly report stopped"], Pass(Row("s:2", "stopped")));
    }

    [Fact]
    public void AStateThatIsNotAnEndNeverHolds()
    {
        Rule("session-ended", "completed|failed|stopped|busy|unknown");
        Assert.Equal([], Pass(Row("s:3", "busy")));
        Assert.Equal([], Pass(Row("s:3", "unknown")));
        // busy → busy is no edge either
        Assert.Equal([], Pass(Row("s:3", "busy")));
        // only the real end, after the busy above was seen
        Assert.Equal(["Quarterly report completed"], Pass(Row("s:3", "completed")));
    }

    [Fact]
    public void AlreadyFinishedOnFirstSightIsNeverAnnounced()
    {
        Rule("session-ended", "completed|failed|stopped");
        // the first pass after the rule arrived only seeds: a row standing in a terminal
        // state then had no watched beginning, so no turn is invented for it
        Assert.Equal([], Pass(Row("s:4", "failed")));
        Assert.Equal([], Pass(Row("s:4", "completed")));
    }

    [Fact]
    public void TheEdgeNeedsABusySeenFirst()
    {
        Rule("session-ended", "");
        Assert.Equal([], Pass(Row("s:5", "busy")));      // seeding
        Assert.Equal(["Quarterly report failed"], Pass(Row("s:5", "failed")));
        Assert.Equal([], Pass(Row("s:5", "failed")));    // once per state
        // a fresh busy → failed is a new turn and is told again
        Assert.Equal([], Pass(Row("s:5", "busy")));
        Assert.Equal(["Quarterly report failed"], Pass(Row("s:5", "failed")));
    }

    [Fact]
    public void ASessionWhoseRowWentAwayIsForgotten()
    {
        Rule("session-ended", "");
        Assert.Equal([], Pass(Row("s:6", "busy")));
        Assert.Equal([], Pass());                        // the row is gone: the state is forgotten
        Assert.Equal([], Pass(Row("s:6", "failed")));    // returned finished: first sight again, no invention
    }

    [Fact]
    public void AReusedSessionIdTellsItsOwnFirstTransition()
    {
        Rule("session-ended", "");
        Assert.Equal([], Pass(Row("s:7", "busy")));
        Assert.Equal(["Quarterly report failed"], Pass(Row("s:7", "failed")));
        Assert.Equal([], Pass());                        // the chat ends, its row goes away
        Assert.Equal([], Pass(Row("s:7", "busy")));      // a new chat reuses the id
        Assert.Equal(["Quarterly report failed"], Pass(Row("s:7", "failed")));
    }

    [Fact]
    public void ARowWithNoDisplayNameSaysNothing()
    {
        // a workspace never named whose transcript folder has no slug leaves the row's
        // display name blank — the only fields left carry the chat's own title, so the
        // turn's end says nothing: a pushed value or notification never names what the
        // user did not name
        Rule("session-ended", "completed|failed|stopped");
        Assert.Equal([], Pass(UnnamedRow("s:8", "busy", "Title chat")));
        Assert.Equal([], Pass(UnnamedRow("s:8", "failed", "Title chat")));
        Assert.Equal([], Pass(UnnamedRow("s:8", "busy", "Title chat")));
        Assert.Equal([], Pass(UnnamedRow("s:8", "completed", "Title chat")));
    }

    [Fact]
    public void AnyToolWhoseSessionReportsTheStatesCounts()
    {
        // no workbuddy hard-coding: the condition is the rule engine's, for every tool
        // whose session carries the states (Codex's completion could map later)
        Rule("session-ended", "completed");
        Assert.Equal([], Pass(Row("s:9", "busy", "Docs job", tool: "codex")));
        Assert.Equal(["Docs job completed"], Pass(Row("s:9", "completed", "Docs job", tool: "codex")));
    }

    [Fact]
    public void TheDetailIsTheDisplayNameOnly()
    {
        // the display name (UntitledName), never a chat title: a rule's notification or
        // pushed value names the workspace, the words the user named
        Rule("session-ended", "failed");
        Assert.Equal([], Pass(Row("s:10", "busy", "KPI dashboard"))); // the watched beginning
        var pushed = Pass(Row("s:10", "failed", "KPI dashboard"));
        Assert.Equal(["KPI dashboard failed"], pushed);
        Assert.DoesNotContain("chat", pushed.Single(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TwoSessionsEndingInTheSamePassAreBothNamed()
    {
        Rule("session-ended", "");
        Assert.Equal([], Pass(Row("s:a", "busy"), Row("s:b", "busy")));
        // one fire, one value: the pass's ends are told together in its detail
        var pushed = Pass(Row("s:a", "failed"), Row("s:b", "failed"));
        var value = Assert.Single(pushed);
        Assert.Contains("Quarterly report failed", value);
        Assert.Contains("·", value); // the second session is named in the same value
    }

    [Fact]
    public void TheRuleFiresTheThenAction()
    {
        // the end-to-end shape the maintainer named: "wake the phone when a turn fails"
        // is a rule with a notify action, not a switch
        Assert.Null(_cfg.Save("""{"workBuddy":{"sessions":true},"rules":[{"id":"wake","when":"session-ended","then":"notify","name":"Turn failed","level":"error","cooldownMin":0}]}"""));
        Assert.Equal([], Pass(Row("s:c", "busy")));
        Assert.Empty(_push.Since(0).Where(e => e.Kind == "notify").ToList());
        Pass(Row("s:c", "failed"));
        var notes = _push.Since(0).Where(e => e.Kind == "notify").ToList();
        Assert.Single(notes);
        var d = notes[0].Data!.Value;
        Assert.Equal("Turn failed", d.GetProperty("title").GetString());
        Assert.Equal("Quarterly report failed", d.GetProperty("text").GetString());
        Assert.Equal("error", d.GetProperty("level").GetString());
        Assert.True(d.GetProperty("wake").GetBoolean()); // an error wakes the phone
    }

    public void Dispose()
    {
        _push.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
