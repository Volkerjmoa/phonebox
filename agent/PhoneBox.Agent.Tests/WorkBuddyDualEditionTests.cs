using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// Tests for the WorkBuddy dual-edition (CN + AI) infrastructure: path resolution,
/// edition detection, context management, session reading per edition, feed merging,
/// and always-allow isolation.
/// </summary>
[Collection("WorkBuddy names")]
public sealed class WorkBuddyDualEditionTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("phonebox-dual-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_home, true); } catch { }
    }

    // ── Path resolution ──

    [Fact]
    public void CnResolverPointsToDotWorkbuddy()
    {
        var r = new CnConfigPathResolver();
        Assert.Equal(WorkBuddyEdition.Cn, r.Edition);
        Assert.EndsWith(".workbuddy", r.DataRoot);
        Assert.DoesNotContain(".workbuddy-ai", r.DataRoot);
    }

    [Fact]
    public void AiResolverPointsToDotWorkbuddyAi()
    {
        var r = new AiConfigPathResolver();
        Assert.Equal(WorkBuddyEdition.Ai, r.Edition);
        Assert.EndsWith(".workbuddy-ai", r.DataRoot);
        Assert.DoesNotContain(".workbuddy", r.DataRoot.Replace(".workbuddy-ai", ""));
    }

    [Fact]
    public void ResolversProduceDifferentPaths()
    {
        var cn = new CnConfigPathResolver();
        var ai = new AiConfigPathResolver();
        Assert.NotEqual(cn.DataRoot, ai.DataRoot);
        Assert.NotEqual(cn.SettingsPath, ai.SettingsPath);
        Assert.NotEqual(cn.DbPath, ai.DbPath);
        Assert.NotEqual(cn.SessionsRoot, ai.SessionsRoot);
        Assert.NotEqual(cn.AlwaysAllowPath, ai.AlwaysAllowPath);
        Assert.NotEqual(cn.ModelUsagePath, ai.ModelUsagePath);
    }

    [Fact]
    public void CnResolverWithHomeDir()
    {
        var r = new CnConfigPathResolver(_home);
        Assert.Equal(Path.Combine(_home, ".workbuddy"), r.DataRoot);
    }

    [Fact]
    public void AiResolverWithHomeDir()
    {
        var r = new AiConfigPathResolver(_home);
        Assert.Equal(Path.Combine(_home, ".workbuddy-ai"), r.DataRoot);
    }

    // ── Edition detection ──

    [Fact]
    public void DetectReturnsEmptyWhenNothingInstalled()
    {
        var cn = new CnConfigPathResolver(_home);
        var ai = new AiConfigPathResolver(_home);
        var found = WorkBuddyEditionDetector.Detect(cn, ai, checkProcesses: false);
        Assert.Empty(found);
    }

    [Fact]
    public void DetectFindsCnWhenDirectoryExists()
    {
        var cn = new CnConfigPathResolver(_home);
        var ai = new AiConfigPathResolver(_home);
        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "sessions"));
        File.WriteAllText(Path.Combine(_home, ".workbuddy", "sessions", "test.json"), "{}");
        var found = WorkBuddyEditionDetector.Detect(cn, ai, checkProcesses: false);
        Assert.Contains(WorkBuddyEdition.Cn, found);
        Assert.DoesNotContain(WorkBuddyEdition.Ai, found);
    }

    [Fact]
    public void DetectFindsAiWhenDirectoryExists()
    {
        var cn = new CnConfigPathResolver(_home);
        var ai = new AiConfigPathResolver(_home);
        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy-ai", "sessions"));
        File.WriteAllText(Path.Combine(_home, ".workbuddy-ai", "sessions", "test.json"), "{}");
        var found = WorkBuddyEditionDetector.Detect(cn, ai, checkProcesses: false);
        Assert.Contains(WorkBuddyEdition.Ai, found);
        Assert.DoesNotContain(WorkBuddyEdition.Cn, found);
    }

    [Fact]
    public void DetectFindsBothWhenBothDirectoriesExist()
    {
        var cn = new CnConfigPathResolver(_home);
        var ai = new AiConfigPathResolver(_home);
        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "sessions"));
        File.WriteAllText(Path.Combine(_home, ".workbuddy", "sessions", "cn.json"), "{}");
        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy-ai", "sessions"));
        File.WriteAllText(Path.Combine(_home, ".workbuddy-ai", "sessions", "ai.json"), "{}");
        var found = WorkBuddyEditionDetector.Detect(cn, ai, checkProcesses: false);
        Assert.Contains(WorkBuddyEdition.Cn, found);
        Assert.Contains(WorkBuddyEdition.Ai, found);
    }

    [Fact]
    public void EmptyDirectoryDoesNotCountAsDetected()
    {
        var cn = new CnConfigPathResolver(_home);
        var ai = new AiConfigPathResolver(_home);
        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy"));
        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy-ai"));
        var found = WorkBuddyEditionDetector.Detect(cn, ai, checkProcesses: false);
        Assert.Empty(found);
    }

    // ── Context manager ──

    [Fact]
    public void FromDetectionCreatesOnlyDetectedEditions()
    {
        var editions = new HashSet<WorkBuddyEdition> { WorkBuddyEdition.Cn };
        var mgr = WorkBuddyEditionContextManager.FromDetection(editions);
        Assert.Single(mgr.Contexts);
        Assert.NotNull(mgr.For(WorkBuddyEdition.Cn));
        Assert.Null(mgr.For(WorkBuddyEdition.Ai));
    }

    [Fact]
    public void FromDetectionCreatesBothEditions()
    {
        var editions = new HashSet<WorkBuddyEdition> { WorkBuddyEdition.Cn, WorkBuddyEdition.Ai };
        var mgr = WorkBuddyEditionContextManager.FromDetection(editions);
        Assert.Equal(2, mgr.Contexts.Count);
        Assert.NotNull(mgr.For(WorkBuddyEdition.Cn));
        Assert.NotNull(mgr.For(WorkBuddyEdition.Ai));
    }

    [Fact]
    public void AllEditionsCreatesBothUnconditionally()
    {
        var mgr = WorkBuddyEditionContextManager.AllEditions();
        Assert.Equal(2, mgr.Contexts.Count);
        Assert.True(mgr.IsAvailable(WorkBuddyEdition.Cn));
        Assert.True(mgr.IsAvailable(WorkBuddyEdition.Ai));
    }

    [Fact]
    public void IsAvailableReturnsTrueOnlyForDetected()
    {
        var editions = new HashSet<WorkBuddyEdition> { WorkBuddyEdition.Ai };
        var mgr = WorkBuddyEditionContextManager.FromDetection(editions);
        Assert.False(mgr.IsAvailable(WorkBuddyEdition.Cn));
        Assert.True(mgr.IsAvailable(WorkBuddyEdition.Ai));
    }

    [Fact]
    public void ContextCarriesCorrectResolver()
    {
        var mgr = WorkBuddyEditionContextManager.AllEditions();
        Assert.IsType<CnConfigPathResolver>(mgr.For(WorkBuddyEdition.Cn)!.Resolver);
        Assert.IsType<AiConfigPathResolver>(mgr.For(WorkBuddyEdition.Ai)!.Resolver);
    }

    // ── Session reading with edition resolvers ──

    [Fact]
    public void CnResolverReadsSessionsWithWorkbuddyPrefix()
    {
        var cn = new CnConfigPathResolver(_home);
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "sessions"));
        File.WriteAllText(Path.Combine(dir.FullName, "1.json"), """
            {"pid":1,"kind":"interactive","sessionId":"cn-chat","cwd":"/work/cn","startedAt":100,"lastHeartbeat":200}
            """);
        var rows = SessionMonitor.ReadWorkBuddy(cn, pid => true, nowMs: 201).ToList();
        var row = Assert.Single(rows);
        Assert.StartsWith("workbuddy:", row.Id);
        Assert.Equal("cn-chat", row.Id["workbuddy:".Length..]);
    }

    [Fact]
    public void AiResolverReadsSessionsWithWorkbuddyAiPrefix()
    {
        var ai = new AiConfigPathResolver(_home);
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy-ai", "sessions"));
        File.WriteAllText(Path.Combine(dir.FullName, "2.json"), """
            {"pid":2,"kind":"interactive","sessionId":"ai-chat","cwd":"/work/ai","startedAt":100,"lastHeartbeat":200}
            """);
        var rows = SessionMonitor.ReadWorkBuddy(ai, pid => true, nowMs: 201).ToList();
        var row = Assert.Single(rows);
        Assert.StartsWith("workbuddy-ai:", row.Id);
        Assert.Equal("ai-chat", row.Id["workbuddy-ai:".Length..]);
    }

    [Fact]
    public void BothResolversReadTheirOwnSessionsIndependently()
    {
        var cn = new CnConfigPathResolver(_home);
        var ai = new AiConfigPathResolver(_home);

        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "sessions"));
        File.WriteAllText(Path.Combine(_home, ".workbuddy", "sessions", "10.json"), """
            {"pid":10,"kind":"interactive","sessionId":"cn-only","cwd":"/work/cn","startedAt":100,"lastHeartbeat":200}
            """);

        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy-ai", "sessions"));
        File.WriteAllText(Path.Combine(_home, ".workbuddy-ai", "sessions", "20.json"), """
            {"pid":20,"kind":"interactive","sessionId":"ai-only","cwd":"/work/ai","startedAt":100,"lastHeartbeat":200}
            """);

        var cnRows = SessionMonitor.ReadWorkBuddy(cn, pid => true, nowMs: 201).ToList();
        var aiRows = SessionMonitor.ReadWorkBuddy(ai, pid => true, nowMs: 201).ToList();

        var cnRow = Assert.Single(cnRows);
        Assert.StartsWith("workbuddy:", cnRow.Id);
        Assert.Equal("cn-only", cnRow.Id["workbuddy:".Length..]);

        var aiRow = Assert.Single(aiRows);
        Assert.StartsWith("workbuddy-ai:", aiRow.Id);
        Assert.Equal("ai-only", aiRow.Id["workbuddy-ai:".Length..]);
    }

    // ── Always allow isolation ──

    [Fact]
    public void AlwaysAllowIsIsolatedBetweenEditions()
    {
        var cn = new CnConfigPathResolver(_home);
        var ai = new AiConfigPathResolver(_home);
        var projectPath = Path.Combine(_home, "Work", "project");

        // Remember a rule for CN edition
        Directory.CreateDirectory(Path.GetDirectoryName(cn.AlwaysAllowPath)!);
        WorkBuddyAlways.Remember(projectPath, "Read", cn);

        // CN edition should have the rule
        Assert.True(WorkBuddyAlways.IsAlways(projectPath, "Read", cn));
        // AI edition should NOT have the rule
        Assert.False(WorkBuddyAlways.IsAlways(projectPath, "Read", ai));

        // AI edition's list should be empty
        Assert.Empty(WorkBuddyAlways.All(ai));
        // CN edition's list should have one entry
        Assert.Single(WorkBuddyAlways.All(cn));
    }

    [Fact]
    public void AlwaysAllowForgetIsIsolated()
    {
        var cn = new CnConfigPathResolver(_home);
        var ai = new AiConfigPathResolver(_home);
        var cnProject = Path.Combine(_home, "Work", "project");
        var aiProject = Path.Combine(_home, "Work", "ai-project");

        Directory.CreateDirectory(Path.GetDirectoryName(cn.AlwaysAllowPath)!);
        WorkBuddyAlways.Remember(cnProject, "Read", cn);
        WorkBuddyAlways.Remember(aiProject, "Read", ai);

        Assert.Single(WorkBuddyAlways.All(cn));
        Assert.Single(WorkBuddyAlways.All(ai));

        // Forget from CN only
        var cnEntry = WorkBuddyAlways.All(cn)[0];
        WorkBuddyAlways.Forget(cnEntry.Key, cn);

        Assert.Empty(WorkBuddyAlways.All(cn));
        Assert.Single(WorkBuddyAlways.All(ai)); // AI unaffected
    }

    // ── WorkBuddyDb with resolver ──

    [Fact]
    public void WorkBuddyDbOpensPerEdition()
    {
        var cn = new CnConfigPathResolver(_home);
        var ai = new AiConfigPathResolver(_home);

        // Create CN edition's database
        Directory.CreateDirectory(Path.GetDirectoryName(cn.DbPath)!);
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + cn.DbPath))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE sessions (id TEXT); INSERT INTO sessions VALUES ('cn-session');";
            cmd.ExecuteNonQuery();
        }

        // Create AI edition's database
        Directory.CreateDirectory(Path.GetDirectoryName(ai.DbPath)!);
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + ai.DbPath))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE sessions (id TEXT); INSERT INTO sessions VALUES ('ai-session');";
            cmd.ExecuteNonQuery();
        }

        // Open CN edition
        using var cnDb = WorkBuddyDb.Open(cn, 5, out var cnReason);
        Assert.NotNull(cnDb);
        Assert.Equal(WorkBuddyDb.Unavailable.None, cnReason);
        using var cnRead = cnDb!.CreateCommand();
        cnRead.CommandText = "SELECT id FROM sessions";
        Assert.Equal("cn-session", cnRead.ExecuteScalar());

        // Open AI edition
        using var aiDb = WorkBuddyDb.Open(ai, 5, out var aiReason);
        Assert.NotNull(aiDb);
        Assert.Equal(WorkBuddyDb.Unavailable.None, aiReason);
        using var aiRead = aiDb!.CreateCommand();
        aiRead.CommandText = "SELECT id FROM sessions";
        Assert.Equal("ai-session", aiRead.ExecuteScalar());
    }

    [Fact]
    public void WorkBuddyDbStampPerEdition()
    {
        var cn = new CnConfigPathResolver(_home);
        var ai = new AiConfigPathResolver(_home);

        // Stamp only reads existing files; create distinct databases for each edition
        Directory.CreateDirectory(Path.GetDirectoryName(cn.DbPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(ai.DbPath)!);
        File.WriteAllBytes(cn.DbPath, new byte[] { 1, 2, 3, 4 });
        File.WriteAllBytes(ai.DbPath, new byte[] { 5, 6, 7, 8, 9 });

        var cnStamp = WorkBuddyDb.Stamp(cn);
        var aiStamp = WorkBuddyDb.Stamp(ai);

        Assert.NotEqual("-", cnStamp);
        Assert.NotEqual("-", aiStamp);
        Assert.NotEqual(cnStamp, aiStamp);
    }

    // ── WorkFeed with editions ──

    [Fact]
    public void WorkFeedBuildWithEditionsIncludesBoth()
    {
        var cn = new CnConfigPathResolver(_home);
        var ai = new AiConfigPathResolver(_home);

        // Create CN session
        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "sessions"));
        File.WriteAllText(Path.Combine(_home, ".workbuddy", "sessions", "30.json"), """
            {"pid":30,"kind":"interactive","sessionId":"feed-cn","cwd":"/work/cn","startedAt":100,"lastHeartbeat":200}
            """);

        // Create AI session
        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy-ai", "sessions"));
        File.WriteAllText(Path.Combine(_home, ".workbuddy-ai", "sessions", "40.json"), """
            {"pid":40,"kind":"interactive","sessionId":"feed-ai","cwd":"/work/ai","startedAt":100,"lastHeartbeat":200}
            """);

        var monitor = new SessionMonitor(NullLogger<SessionMonitor>.Instance);
        monitor.Editions = WorkBuddyEditionContextManager.AllEditions();

        var gh = new GitHubMonitor(NullLogger<GitHubMonitor>.Instance);

        var feed = WorkFeed.Build(monitor, gh, new WorkBuddyConfig
        {
            Sessions = true,
            ShowProgress = true,
            ShareSessionTitles = true,
            ProgressDetail = WorkBuddyProgressDetail.Off,
        }, homeDir: _home, editions: monitor.Editions);

        var json = JsonSerializer.Serialize(feed);
        using var doc = JsonDocument.Parse(json);
        var sessions = doc.RootElement.GetProperty("sessions").EnumerateArray().ToList();

        // Should have both editions' sessions
        var cnSession = sessions.FirstOrDefault(s => s.GetProperty("id").GetString()?.StartsWith("workbuddy:") == true);
        var aiSession = sessions.FirstOrDefault(s => s.GetProperty("id").GetString()?.StartsWith("workbuddy-ai:") == true);

        Assert.NotNull(cnSession);
        Assert.NotNull(aiSession);
    }

    [Fact]
    public void WorkFeedBuildWithoutEditionsOnlyHasCn()
    {
        var cn = new CnConfigPathResolver(_home);

        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "sessions"));
        File.WriteAllText(Path.Combine(_home, ".workbuddy", "sessions", "50.json"), """
            {"pid":50,"kind":"interactive","sessionId":"only-cn","cwd":"/work/cn","startedAt":100,"lastHeartbeat":200}
            """);

        var monitor = new SessionMonitor(NullLogger<SessionMonitor>.Instance);

        var gh = new GitHubMonitor(NullLogger<GitHubMonitor>.Instance);

        var feed = WorkFeed.Build(monitor, gh, new WorkBuddyConfig
        {
            Sessions = true,
            ShowProgress = true,
            ShareSessionTitles = true,
            ProgressDetail = WorkBuddyProgressDetail.Off,
        }, homeDir: _home, editions: null);

        var json = JsonSerializer.Serialize(feed);
        using var doc = JsonDocument.Parse(json);
        var sessions = doc.RootElement.GetProperty("sessions").EnumerateArray().ToList();

        var cnSession = sessions.FirstOrDefault(s => s.GetProperty("id").GetString()?.StartsWith("workbuddy:") == true);
        Assert.NotNull(cnSession);
    }

    // ── Backward compatibility ──

    [Fact]
    public void OldHomeDirApiStillWorks()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "sessions"));
        File.WriteAllText(Path.Combine(dir.FullName, "60.json"), """
            {"pid":60,"kind":"interactive","sessionId":"legacy","cwd":"/work/legacy","startedAt":100,"lastHeartbeat":200}
            """);

        // Old-style ReadWorkBuddy(string? homeDir) should still work
        var rows = SessionMonitor.ReadWorkBuddy(_home, pid => true, nowMs: 201).ToList();
        var row = Assert.Single(rows);
        Assert.StartsWith("workbuddy:", row.Id);
        Assert.Equal("legacy", row.Id["workbuddy:".Length..]);
    }

    [Fact]
    public void OldWorkBuddyDbPathApiStillWorks()
    {
        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy"));
        var path = WorkBuddyDb.Path(_home);
        Assert.NotNull(path);
        Assert.EndsWith(Path.Combine(".workbuddy", "workbuddy.db"), path);
    }

    [Fact]
    public void OldWorkBuddyDbOpenApiStillWorks()
    {
        var dbDir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy"));
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + Path.Combine(dbDir.FullName, "workbuddy.db")))
        {
            con.Open();
            using var cmd = con.CreateCommand();
            cmd.CommandText = "CREATE TABLE sessions (id TEXT); INSERT INTO sessions VALUES ('old-api');";
            cmd.ExecuteNonQuery();
        }

        using var db = WorkBuddyDb.Open(_home, 5, out var reason);
        Assert.NotNull(db);
        Assert.Equal(WorkBuddyDb.Unavailable.None, reason);
    }

    // ── Edge cases ──

    [Fact]
    public void ReadWorkBuddyWithResolverHandlesMissingDirectory()
    {
        var cn = new CnConfigPathResolver(_home);
        // No .workbuddy directory at all
        var rows = SessionMonitor.ReadWorkBuddy(cn, pid => true, nowMs: 201);
        Assert.Empty(rows);
    }

    [Fact]
    public void ReadWorkBuddyWithAiResolverHandlesMissingDirectory()
    {
        var ai = new AiConfigPathResolver(_home);
        var rows = SessionMonitor.ReadWorkBuddy(ai, pid => true, nowMs: 201);
        Assert.Empty(rows);
    }

    [Fact]
    public void WorkBuddyDbOpenWithResolverHandlesMissingFile()
    {
        var cn = new CnConfigPathResolver(_home);
        using var db = WorkBuddyDb.Open(cn, 5, out var reason);
        Assert.Null(db);
        Assert.Equal(WorkBuddyDb.Unavailable.Missing, reason);
    }

    [Fact]
    public void WorkBuddyEditionContextManagerFromEmptyDetection()
    {
        var mgr = WorkBuddyEditionContextManager.FromDetection(new HashSet<WorkBuddyEdition>());
        Assert.Empty(mgr.Contexts);
        Assert.Null(mgr.For(WorkBuddyEdition.Cn));
        Assert.Null(mgr.For(WorkBuddyEdition.Ai));
    }

    [Fact]
    public void WorkBuddyEditionContextManagerIsAvailableOnEmpty()
    {
        var mgr = WorkBuddyEditionContextManager.FromDetection(new HashSet<WorkBuddyEdition>());
        Assert.False(mgr.IsAvailable(WorkBuddyEdition.Cn));
        Assert.False(mgr.IsAvailable(WorkBuddyEdition.Ai));
    }
}
