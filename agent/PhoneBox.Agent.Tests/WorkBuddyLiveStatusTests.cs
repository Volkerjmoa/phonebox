using Microsoft.Data.Sqlite;
using PhoneBox.Agent;
using Xunit;

// WorkBuddyLiveStatus owns one static cache and one static clock hook: like the WorkBuddyNames cache,
// these tests must not run beside another fixture that reads through the same reader.
[Collection("WorkBuddy names")]
public sealed class WorkBuddyLiveStatusTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("phonebox-live-status-").FullName;
    private readonly Func<long> _originalClock;
    private readonly Func<long> _originalUnixNow;
    private long _now = 1_800_000_000_000;
    private long _unixNow = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public WorkBuddyLiveStatusTests()
    {
        _originalClock = WorkBuddyLiveStatus.Clock;
        _originalUnixNow = WorkBuddyLiveStatus.UnixNow;
        WorkBuddyLiveStatus.Clock = () => _now;
        WorkBuddyLiveStatus.UnixNow = () => _unixNow;
        WorkBuddyLiveStatus.Forget();
    }

    public void Dispose()
    {
        WorkBuddyLiveStatus.Forget();
        WorkBuddyLiveStatus.Clock = _originalClock;
        WorkBuddyLiveStatus.UnixNow = _originalUnixNow;
        try { Directory.Delete(_home, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private string DbPath => Path.Combine(_home, ".workbuddy", "workbuddy.db");

    private SqliteConnection Connect(string path) =>
        new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());

    private void WriteStoreStatus(string sessionId, string rawStatus, long? lastActivity = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        using var con = Connect(DbPath);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "CREATE TABLE sessions (id TEXT, status TEXT, last_activity_at INTEGER, deleted_at INTEGER); "
                        + "INSERT INTO sessions (id, status, last_activity_at, deleted_at) VALUES ($id, $st, $la, 0);";
        cmd.Parameters.AddWithValue("$id", sessionId);
        cmd.Parameters.AddWithValue("$st", rawStatus);
        cmd.Parameters.AddWithValue("$la", lastActivity ?? _unixNow);
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection LockStore()
    {
        var locker = Connect(DbPath);
        locker.Open();
        using var begin = locker.CreateCommand();
        begin.CommandText = "BEGIN EXCLUSIVE;";
        begin.ExecuteNonQuery();
        return locker;
    }

    private static void Unlock(SqliteConnection locker)
    {
        using var rollback = locker.CreateCommand();
        rollback.CommandText = "ROLLBACK;";
        rollback.ExecuteNonQuery();
    }

    /// <summary>No store yet: the reader has no opinion, and a failed read must not be remembered as a
    /// reliable empty table that would keep answering even after WorkBuddy creates the store.</summary>
    [Fact]
    public void MissingStoreHasNoOpinion()
    {
        Assert.Null(WorkBuddyLiveStatus.Status(_home, "session-missing"));
    }

    /// <summary>A store WorkBuddy holds with an exclusive lock cannot be read: the caller keeps its
    /// transcript's judgement rather than treating the failure as "this session is not in the store".</summary>
    [Fact]
    public void ExclusivelyLockedStoreHasNoOpinion()
    {
        const string id = "session-locked";
        WriteStoreStatus(id, "working");
        using var locker = LockStore();

        Assert.Null(WorkBuddyLiveStatus.Status(_home, id));
    }

    /// <summary>A stale "working" row (WorkBuddy closed or crashed, last_activity_at older than the
    /// override TTL) must not answer as busy: the caller keeps its transcript's terminal verdict and
    /// the finish chime is not suppressed.</summary>
    [Fact]
    public void StaleWorkingRowIsNotAnOverride()
    {
        const string id = "session-stale";
        var stale = _unixNow - WorkBuddyLiveStatus.OverrideTtlMs - 1;
        WriteStoreStatus(id, "working", lastActivity: stale);

        Assert.Null(WorkBuddyLiveStatus.Status(_home, id));
    }

    /// <summary>A cached "working" row must age out on the same wall-clock window a fresh
    /// read applies: the stamp does not move while WorkBuddy idles, so without a per-row
    /// re-check the cache would pin a crashed WorkBuddy busy until its next write.</summary>
    [Fact]
    public void AWorkingRowAgesOutOfTheOverrideWithoutAStoreWrite()
    {
        const string id = "session-age-out";
        WriteStoreStatus(id, "working");

        // fresh read: the row is inside the window and overrides the transcript
        Assert.Equal("working", WorkBuddyLiveStatus.Status(_home, id));

        // real time moves past the window while the store is never written again;
        // the stamp is unchanged, so the cache answers — but the row is now stale
        _unixNow += WorkBuddyLiveStatus.OverrideTtlMs + 1;

        Assert.Null(WorkBuddyLiveStatus.Status(_home, id));
    }

    /// <summary>A deleted row (deleted_at &gt; 0) must not answer as busy either.</summary>
    [Fact]
    public void DeletedRowIsNotAnOverride()
    {
        const string id = "session-deleted";
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        using var con = Connect(DbPath);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "CREATE TABLE sessions (id TEXT, status TEXT, last_activity_at INTEGER, deleted_at INTEGER); "
                        + "INSERT INTO sessions (id, status, last_activity_at, deleted_at) VALUES ($id, 'working', $la, 1);";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$la", _unixNow);
        cmd.ExecuteNonQuery();

        Assert.Null(WorkBuddyLiveStatus.Status(_home, id));
    }

    /// <summary>The WAL stamp does not move when a store is merely unlocked: a failed read cached as
    /// authoritative would answer null forever. The failure must stay a "no opinion" until RetryAt,
    /// then be retried even though the stamp never changed — and the retry must see the real status.</summary>
    [Fact]
    public void AStoreThatUnlocksWithoutAWriteIsRetriedAfterTheInterval()
    {
        const string id = "session-recover";
        WriteStoreStatus(id, "working");
        using var locker = LockStore();

        // the first read fails while WorkBuddy holds the store
        Assert.Null(WorkBuddyLiveStatus.Status(_home, id));

        // unlocking writes nothing, so the stamp stays the same as the failed read's stamp
        Unlock(locker);
        _now += WorkBuddyLiveStatus.RetryMs - 1;
        Assert.Null(WorkBuddyLiveStatus.Status(_home, id)); // still inside the retry window: no re-read

        // at the boundary the failed entry is retried and the store's own answer comes through
        _now += 1;
        Assert.Equal("working", WorkBuddyLiveStatus.Status(_home, id));
    }
}
