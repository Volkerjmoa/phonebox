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
    private long _now = 1_800_000_000_000;

    public WorkBuddyLiveStatusTests()
    {
        _originalClock = WorkBuddyLiveStatus.Clock;
        WorkBuddyLiveStatus.Clock = () => _now;
        WorkBuddyLiveStatus.Forget();
    }

    public void Dispose()
    {
        WorkBuddyLiveStatus.Forget();
        WorkBuddyLiveStatus.Clock = _originalClock;
        try { Directory.Delete(_home, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private string DbPath => Path.Combine(_home, ".workbuddy", "workbuddy.db");

    private SqliteConnection Connect(string path) =>
        new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());

    private void WriteStoreStatus(string sessionId, string rawStatus)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        using var con = Connect(DbPath);
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "CREATE TABLE sessions (id TEXT, status TEXT); "
                        + "INSERT INTO sessions (id, status) VALUES ($id, $st);";
        cmd.Parameters.AddWithValue("$id", sessionId);
        cmd.Parameters.AddWithValue("$st", rawStatus);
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
