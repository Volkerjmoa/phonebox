using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

public sealed class CopilotSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pb-copilot-sessions-" + Guid.NewGuid());

    private static CopilotSessionData Row(string id = "s") => new(id, null, null, null, null, null, 10, 20, false, null, null, null, null, null, null, false);

    private void CreateDb(string home, string name, string sql)
    {
        var dir = Path.Combine(home, ".copilot");
        Directory.CreateDirectory(dir);
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, name), Pooling = false }.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public void RunningSessionIsBusy()
    {
        var s = CopilotSessions.Project(Row() with { IsRunning = true, LastActivity = "agent_asking", LastActivityAtMs = 30, Model = "m", InputTokens = 7, OutputTokens = 3 }, false);
        Assert.Equal("copilot:s", s.Id);
        Assert.Equal("copilot", s.Tool);
        Assert.Equal("busy", s.Status);
        Assert.Null(s.WaitingFor);
        Assert.Equal(30, s.Since);
        Assert.Equal(10, s.StartedAt);
        Assert.Equal("m", s.Model);
        Assert.Equal(10, s.TotalTokens);
    }

    [Fact]
    public void AskingSessionIsWaitingWithQuestion()
    {
        var s = CopilotSessions.Project(Row() with { LastActivity = "agent_asking" }, false);
        Assert.Equal("waiting", s.Status);
        Assert.Equal("question", s.WaitingFor);
        Assert.Equal(20, s.Since);
    }

    [Fact]
    public void IdleSessionIsIdle()
    {
        var s = CopilotSessions.Project(Row(), false);
        Assert.Equal("idle", s.Status);
        Assert.Null(s.WaitingFor);
        Assert.Null(s.TotalTokens);
    }

    [Fact]
    public void ProjectPrefersProjectThenWorkspaceThenCwdBasename()
    {
        var row = Row() with { Project = "project", WorkspaceName = "workspace", Cwd = "/home/user/repo/" };
        Assert.Equal("project", CopilotSessions.Project(row, false).Project);
        Assert.Equal("workspace", CopilotSessions.Project(row with { Project = " " }, false).Project);
        Assert.Equal("repo", CopilotSessions.Project(row with { Project = null, WorkspaceName = null }, false).Project);
        Assert.Equal("Copilot", CopilotSessions.Project(Row(), false).Name);
    }

    [Fact]
    public void TitleSharedOnlyWhenEnabled()
    {
        var row = Row() with { Title = "private", Project = "repo" };
        var hidden = CopilotSessions.Project(row, false);
        Assert.Equal("repo", hidden.Name);
        Assert.Null(hidden.Title);
        var shown = CopilotSessions.Project(row, true);
        Assert.Equal("private", shown.Name);
        Assert.Equal("private", shown.Title);
        Assert.Equal("repo", CopilotSessions.Project(row with { Title = " " }, true).Name);
    }

    [Fact]
    public void ContextPercentClampedAndNullWhenMissing()
    {
        Assert.Equal(100, CopilotSessions.Project(Row() with { ContextTokens = 200, ContextLimit = 100 }, false).ContextPercent);
        Assert.Equal(0, CopilotSessions.Project(Row() with { ContextTokens = -1, ContextLimit = 100 }, false).ContextPercent);
        Assert.Equal(25, CopilotSessions.Project(Row() with { ContextTokens = 1, ContextLimit = 4 }, false).ContextPercent);
        Assert.Null(CopilotSessions.Project(Row() with { ContextTokens = 1, ContextLimit = 0 }, false).ContextPercent);
        Assert.Null(CopilotSessions.Project(Row() with { ContextLimit = 100 }, false).ContextPercent);
    }

    [Fact]
    public void AppRowWinsOverStoreForSameId()
    {
        var s = Assert.Single(CopilotSessions.Merge([Row() with { Project = "app" }], [Row() with { Project = "store" }], false, 0));
        Assert.Equal("app", s.Project);
    }

    [Fact]
    public void StoreFillsSessionsMissingFromApp()
    {
        var rows = CopilotSessions.Merge([Row("app")], [Row("store")], false, 0);
        Assert.Contains(rows, s => s.Id == "copilot:app");
        Assert.Contains(rows, s => s.Id == "copilot:store");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArchivedAppSessionDoesNotReturnFromStore(bool locked)
    {
        CreateDb(_root, "data.db", "CREATE TABLE sessions (id TEXT, archived_at TEXT); INSERT INTO sessions VALUES ('archived', '2026-01-01'), ('app', NULL);");
        CreateDb(_root, "session-store.db", "CREATE TABLE sessions (id TEXT); INSERT INTO sessions VALUES ('archived'), ('store');");
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_root, ".copilot", "data.db"), Pooling = false }.ToString());
        if (locked)
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "BEGIN EXCLUSIVE;";
            cmd.ExecuteNonQuery();
        }
        var rows = CopilotSessions.ReadAll(new(), _root, 0, tempRoot: _root);
        Assert.DoesNotContain(rows, s => s.Id == "copilot:archived");
        Assert.Contains(rows, s => s.Id == "copilot:app");
        Assert.Contains(rows, s => s.Id == "copilot:store");
    }

    [Fact]
    public void ArchivedSessionsExcludedAndCapTenWithActiveFirst()
    {
        var rows = Enumerable.Range(0, 10).Select(i => Row("idle" + i) with { UpdatedAtMs = 100 + i }).ToList();
        rows.Add(Row("running") with { IsRunning = true, UpdatedAtMs = 1 });
        rows.Add(Row("asking") with { LastActivity = "agent_asking", UpdatedAtMs = 2 });
        rows.Add(Row("archived") with { IsRunning = true, Archived = true });
        var merged = CopilotSessions.Merge(rows, [], false, 0);
        Assert.Equal(10, merged.Count);
        Assert.Equal("copilot:asking", merged[0].Id);
        Assert.Equal("copilot:running", merged[1].Id);
        Assert.Equal("copilot:idle9", merged[2].Id);
        Assert.DoesNotContain(merged, s => s.Id == "copilot:archived");
    }

    [Fact]
    public void MissingDatabasesReturnEmptyList() => Assert.Empty(CopilotSessions.ReadAll(new(), _root, 0));

    [Fact]
    public void ReadAllDoesNotOpenWslWhenDisabledOrNotWindows()
    {
        CreateDb(_root, "data.db", "CREATE TABLE sessions (id TEXT); INSERT INTO sessions VALUES ('local');");
        IReadOnlyList<WslHomes.Entry> Running() => throw new InvalidOperationException("must not be called");
        Assert.Equal("copilot:local", Assert.Single(CopilotSessions.ReadAll(new() { WatchWsl = false }, _root, 0, Running, true)).Id);
        Assert.Equal("copilot:local", Assert.Single(CopilotSessions.ReadAll(new() { WatchWsl = true }, _root, 0, Running, false)).Id);
    }

    [Fact]
    public void ReadAllReadsEachRunningDistroStore()
    {
        var home1 = Path.Combine(_root, "one");
        var home2 = Path.Combine(_root, "two");
        CreateDb(home1, "session-store.db", "CREATE TABLE sessions (id TEXT, summary TEXT); INSERT INTO sessions VALUES ('one', 'private');");
        CreateDb(home2, "session-store.db", "CREATE TABLE sessions (id TEXT); INSERT INTO sessions VALUES ('two');");
        var rows = CopilotSessions.ReadAll(new(), Path.Combine(_root, "local"), 0,
            () => [new("one", "root1", home1), new("two", "root2", home2)], true, _root);
        Assert.Contains(rows, s => s.Id == "copilot:one" && s.Title == null && s.Name != "private");
        Assert.Contains(rows, s => s.Id == "copilot:two");
        Assert.Empty(Directory.GetDirectories(_root, "pb-copilot-*"));
    }

    [Fact]
    public void StoreCacheRespectsCadenceTitlesAndRunningWsl()
    {
        var wsl = Path.Combine(_root, "wsl");
        CreateDb(_root, "session-store.db", "CREATE TABLE sessions (id TEXT, summary TEXT); INSERT INTO sessions VALUES ('local', 'secret');");
        CreateDb(wsl, "session-store.db", "CREATE TABLE sessions (id TEXT); INSERT INTO sessions VALUES ('wsl');");
        var cache = new CopilotSessions.StoreCache();
        var cfg = new CopilotConfig { ShareSessionTitles = true };
        IReadOnlyList<WslHomes.Entry> Running() => [new("one", "user", wsl)];
        var first = CopilotSessions.ReadAll(cfg, _root, 1000, Running, true, _root, cache);
        Assert.Equal("secret", Assert.Single(first, s => s.Id == "copilot:local").Title);
        using (var c = new SqliteConnection($"Data Source={Path.Combine(_root, ".copilot", "session-store.db")}"))
        {
            c.Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO sessions VALUES ('new', 'new title')"; cmd.ExecuteNonQuery();
        }
        cfg.ShareSessionTitles = false;
        cfg.WatchWsl = false;
        var cached = CopilotSessions.ReadAll(cfg, _root, 30000, Running, true, _root, cache);
        Assert.Null(Assert.Single(cached).Title);
        Assert.Equal("copilot:local", cached[0].Id);
        var refreshed = CopilotSessions.ReadAll(cfg, _root, 31000, Running, true, _root, cache);
        Assert.Contains(refreshed, s => s.Id == "copilot:new" && s.Title == null);
        cfg.ShareSessionTitles = true;
        cfg.WatchWsl = true;
        var enabled = CopilotSessions.ReadAll(cfg, _root, 31001, Running, true, _root, cache);
        Assert.Contains(enabled, s => s.Id == "copilot:wsl");
        Assert.All(enabled, s => Assert.Null(s.Title));
        var later = CopilotSessions.ReadAll(cfg, _root, 61000, () => [], true, _root, cache);
        Assert.DoesNotContain(later, s => s.Id == "copilot:wsl");
        Assert.Equal("secret", Assert.Single(later, s => s.Id == "copilot:local").Title);
    }

    [Fact]
    public void AppRefreshesWhileStoreRowsRemainCached()
    {
        CreateDb(_root, "data.db", "CREATE TABLE sessions (id TEXT, is_running INTEGER); INSERT INTO sessions VALUES ('app', 0);");
        CreateDb(_root, "session-store.db", "CREATE TABLE sessions (id TEXT); INSERT INTO sessions VALUES ('store');");
        var cache = new CopilotSessions.StoreCache();
        Assert.Equal("idle", Assert.Single(CopilotSessions.ReadAll(new(), _root, 1000, tempRoot: _root, cache: cache), s => s.Id == "copilot:app").Status);
        using (var c = new SqliteConnection($"Data Source={Path.Combine(_root, ".copilot", "data.db")}"))
        {
            c.Open(); using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE sessions SET is_running=1"; cmd.ExecuteNonQuery();
        }
        var rows = CopilotSessions.ReadAll(new(), _root, 2000, tempRoot: _root, cache: cache);
        Assert.Equal("busy", Assert.Single(rows, s => s.Id == "copilot:app").Status);
        Assert.Contains(rows, s => s.Id == "copilot:store");
    }

    [Fact]
    public void SourceFailureDoesNotHideOtherSources()
    {
        CreateDb(_root, "session-store.db", "CREATE TABLE sessions (id TEXT); INSERT INTO sessions VALUES ('store');");
        File.WriteAllText(Path.Combine(_root, ".copilot", "data.db"), "not sqlite");
        var rows = CopilotSessions.ReadAll(new(), _root, 0, () => throw new InvalidOperationException(), true, _root);
        Assert.Equal("copilot:store", Assert.Single(rows).Id);
    }

    [Fact]
    public void SnapshotRemovesPreviouslySharedTitleImmediatelyWhenDisabled()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "config.json");
        File.WriteAllText(path, """{"copilot":{"shareSessionTitles":true}}""");
        var monitor = new SessionMonitor(NullLogger<SessionMonitor>.Instance, new ConfigStore(path))
        {
            Sessions = [CopilotSessions.Project(Row() with { Project = "repo", Title = "private" }, true)]
        };
        Assert.Equal("private", Assert.Single(monitor.Snapshot()).Name);
        File.WriteAllText(path, """{"copilot":{"shareSessionTitles":false}}""");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        var row = Assert.Single(monitor.Snapshot());
        Assert.Equal("repo", row.Name);
        Assert.Null(row.Title);
    }

    [Fact]
    public void LockedAppFallsBackToSnapshot()
    {
        CreateDb(_root, "data.db", "CREATE TABLE sessions (id TEXT); INSERT INTO sessions VALUES ('committed');");
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(_root, ".copilot", "data.db"), Pooling = false }.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "BEGIN EXCLUSIVE;";
        cmd.ExecuteNonQuery();
        Assert.Empty(CopilotDb.ReadApp(Path.Combine(_root, ".copilot", "data.db"), false));
        Assert.Equal("copilot:committed", Assert.Single(CopilotSessions.ReadAll(new(), _root, 0, tempRoot: _root)).Id);
        Assert.Empty(Directory.GetDirectories(_root, "pb-copilot-*"));
    }
}
