using System.Text;
using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// Tests for reading both WorkBuddy editions (CN + Global) beside each other: the
/// Global edition's own root is read the same way, ids carry the edition's prefix, and
/// a projects folder both editions can see (a symlink layout) cannot make one edition
/// claim the other's chats — each edition's own workbuddy.db settles transcript ownership.
/// </summary>
[Collection("WorkBuddy names")] // ReadWorkBuddy goes through the static WorkBuddyNames cache
public sealed class WorkBuddyDualEditionTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("phonebox-dual-").FullName;
    private readonly long _now = 1_800_000_000_000;

    public WorkBuddyDualEditionTests()
    {
        // the transcript listing is cached for half a minute in a real run; a test writes and reads at once
        SessionMonitor.ForgetWorkBuddyDiscovery();
    }

    public void Dispose()
    {
        try { Directory.Delete(_home, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The Global edition's root is read exactly like the CN one: same layout, own prefix.</summary>
    [Fact]
    public void GlobalEditionStatusFilesCarryTheirOwnPrefix()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy-ai", "sessions"));
        File.WriteAllText(Path.Combine(dir.FullName, "77.json"), """
            {"pid":77,"kind":"interactive","sessionId":"global-chat","cwd":"/work/global","startedAt":100,
             "lastHeartbeat":200,"model":"fixture-model"}
            """);

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, _ => true, nowMs: 201, edition: WorkBuddyEdition.Global));
        Assert.Equal("workbuddy-ai:global-chat", row.Id);
        Assert.Equal("global", row.Project);
        Assert.Equal("busy", row.Status);

        // the CN read of the same home answers nothing: the chat is in the Global root alone
        Assert.Empty(SessionMonitor.ReadWorkBuddy(_home, _ => true, nowMs: 201));
    }

    /// <summary>A transcript under the Global root gets the Global prefix too.</summary>
    [Fact]
    public void GlobalEditionTranscriptsCarryTheirOwnPrefix()
    {
        var id = "e4c6ecb8-1234-5678-9abc-def012345678";
        WriteTranscript(".workbuddy-ai", "d-work-global", id, _now - 30_000);
        SessionMonitor.ForgetWorkBuddyDiscovery();

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now, edition: WorkBuddyEdition.Global));
        Assert.Equal("workbuddy-ai:" + id, row.Id);
    }

    /// <summary>The layout that started this: both editions symlink their projects roots to one
    /// physical folder. A transcript is claimed only by the edition whose own workbuddy.db
    /// registers the id, so a Global chat never appears as a CN row and the other way round.</summary>
    [Fact]
    public void SharedProjectsTranscriptsAreClaimedOnlyByTheirEditionsDb()
    {
        var shared = Directory.CreateDirectory(Path.Combine(_home, "shared-projects")).FullName;
        const string cnId = "0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0";
        const string glId = "e4c6ecb8-1234-5678-9abc-def012345678";

        // Each store registers only its own session; both transcripts live in the one shared folder.
        WriteSessionIds(Path.Combine(_home, ".workbuddy", "workbuddy.db"), cnId);
        WriteSessionIds(Path.Combine(_home, ".workbuddy-ai", "workbuddy.db"), glId);
        WriteSharedTranscript(shared, cnId, _now - 30_000);
        WriteSharedTranscript(shared, glId, _now - 30_000);
        ShareProjectsRoot(".workbuddy", shared);
        ShareProjectsRoot(".workbuddy-ai", shared);
        SessionMonitor.ForgetWorkBuddyDiscovery();

        var cnRows = SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now).ToList();
        var glRows = SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now, edition: WorkBuddyEdition.Global).ToList();

        Assert.Equal("workbuddy:" + cnId, Assert.Single(cnRows).Id);
        Assert.Equal("workbuddy-ai:" + glId, Assert.Single(glRows).Id);
        Assert.DoesNotContain(cnRows, r => r.Id.Contains(glId));
        Assert.DoesNotContain(glRows, r => r.Id.Contains(cnId));
    }

    /// <summary>A transcript registered only in the CN store is never claimed by the Global read,
    /// even though both reads walk the same physical folder.</summary>
    [Fact]
    public void SharedTranscriptRegisteredOnlyInCnIsNotClaimedByGlobal()
    {
        var shared = Directory.CreateDirectory(Path.Combine(_home, "shared-projects-cn")).FullName;
        const string cnId = "7af230f7-1234-5678-9abc-def012345678";

        WriteSessionIds(Path.Combine(_home, ".workbuddy", "workbuddy.db"), cnId);
        WriteSessionIds(Path.Combine(_home, ".workbuddy-ai", "workbuddy.db"), "e4c6ecb8-0000-0000-0000-000000000000");
        WriteSharedTranscript(shared, cnId, _now - 30_000);
        ShareProjectsRoot(".workbuddy", shared);
        ShareProjectsRoot(".workbuddy-ai", shared);
        SessionMonitor.ForgetWorkBuddyDiscovery();

        Assert.Single(SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now));
        Assert.Empty(SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now, edition: WorkBuddyEdition.Global));
    }

    /// <summary>No store for either edition: the registry is unavailable, the pre-edition
    /// behaviour stands and the transcripts are still read — a broken DB never empties the phone.</summary>
    [Fact]
    public void NoDbFallsBackToUnfilteredTranscripts()
    {
        var shared = Directory.CreateDirectory(Path.Combine(_home, "shared-projects-nodb")).FullName;
        const string id = "85d02184-1234-5678-9abc-def012345678";

        WriteSharedTranscript(shared, id, _now - 30_000);
        ShareProjectsRoot(".workbuddy", shared);
        ShareProjectsRoot(".workbuddy-ai", shared);
        SessionMonitor.ForgetWorkBuddyDiscovery();

        var cnRow = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now));
        Assert.Equal("workbuddy:" + id, cnRow.Id);
        var glRow = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now, edition: WorkBuddyEdition.Global));
        Assert.Equal("workbuddy-ai:" + id, glRow.Id);
    }

    /// <summary>The id-prefix split the feed and endpoints route on: a Global id names the
    /// Global edition, a CN id names the CN one, and a bare id stays with the CN default.</summary>
    [Fact]
    public void PrefixSplitRoutesEachEdition()
    {
        Assert.True(WorkFeed.TryStripWorkBuddyPrefix("workbuddy-ai:e4c6", null, out var glBare, out var gl));
        Assert.Equal("e4c6", glBare);
        Assert.Equal(WorkBuddyEdition.Global, gl);

        Assert.True(WorkFeed.TryStripWorkBuddyPrefix("workbuddy:0f1e", null, out var cnBare, out var cn));
        Assert.Equal("0f1e", cnBare);
        Assert.Equal(WorkBuddyEdition.Cn, cn);

        // a bare id (the shape the phone used before prefixes existed) is not a row
        // this feed routes: the session-list steps and changes never carried one, and the
        // usage endpoint keeps handling the bare shape on its own
        Assert.False(WorkFeed.TryStripWorkBuddyPrefix("85d0", null, out _, out _));

        // a bare "workbuddy" with nothing after the colon is not an id this feed carries
        Assert.False(WorkFeed.TryStripWorkBuddyPrefix("workbuddy:", null, out _, out _));
    }

    // ── fixtures ──

    /// <summary>The transcript fixtures use forward slashes: CI runs `dotnet test` on ubuntu
    /// and macos too, where a backslash is an ordinary character of a directory name.</summary>
    private void WriteTranscript(string editionFolder, string workspace, string sessionId, long writtenAt)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, editionFolder, "projects", workspace));
        var path = Path.Combine(dir.FullName, sessionId + ".jsonl");
        File.WriteAllText(path, Record() + "\n", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeMilliseconds(writtenAt).UtcDateTime);
    }

    private static void WriteSharedTranscript(string sharedRoot, string sessionId, long writtenAt)
    {
        var dir = Directory.CreateDirectory(Path.Combine(sharedRoot, "d-work-shared"));
        var path = Path.Combine(dir.FullName, sessionId + ".jsonl");
        File.WriteAllText(path, Record() + "\n", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeMilliseconds(writtenAt).UtcDateTime);
    }

    private static string Record() =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["type"] = "message",
            ["sessionId"] = "x",
            ["cwd"] = "D:/work/shared",
            ["timestamp"] = 1,
        });

    /// <summary>Points an edition's projects root at one physical folder, the shared layout
    /// both editions were found using on the machine that started this work. A symlink is
    /// made when the filesystem allows one; where it does not (some CI runners), the shared
    /// folder's own files are copied across — the read-side assertions hold either way,
    /// because what the test needs is "both roots name the same transcripts".</summary>
    private void ShareProjectsRoot(string editionFolder, string physical)
    {
        var root = Path.Combine(_home, editionFolder, "projects");
        Directory.CreateDirectory(root);
        try
        {
            Directory.Delete(root);
            Directory.CreateSymbolicLink(root, physical);
        }
        catch (IOException)
        {
            foreach (var file in Directory.GetFiles(physical, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(root, Path.GetRelativePath(physical, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }
    }

    private static void WriteSessionIds(string dbPath, params string[] ids)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        using var con = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + dbPath);
        con.Open();
        using (var create = con.CreateCommand())
        {
            create.CommandText = "CREATE TABLE sessions (id TEXT);";
            create.ExecuteNonQuery();
        }
        foreach (var id in ids)
        {
            using var ins = con.CreateCommand();
            ins.CommandText = "INSERT INTO sessions (id) VALUES ($id);";
            ins.Parameters.AddWithValue("$id", id);
            ins.ExecuteNonQuery();
        }
    }
}
