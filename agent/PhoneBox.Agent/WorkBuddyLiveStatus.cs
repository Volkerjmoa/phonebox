using Microsoft.Data.Sqlite;

namespace PhoneBox.Agent;

/// <summary>
/// The one question WorkBuddy's own store can settle that a transcript cannot: is this chat still
/// running? A transcript's terminal record ends a turn, not the chat — WorkBuddy keeps the session
/// recorded as "working" while the user may still send another message. The live feed used to read a
/// quiet transcript's last turn as "completed" and show a green, finished row while the store still
/// said working. This reader answers that one question from sessions.status in workbuddy.db, read-only
/// and cached against the store's stamp (the same gate WorkBuddyHistory uses).
///
/// Only id and status leave the store — no cwd, no title, no prompt, no bookkeeping time. A store that
/// is missing, locked or unreadable answers null ("no opinion") and is retried on a bounded interval,
/// because such a failure does not change the store's stamp. An old store with no status column also
/// answers null, but that empty answer is reliable and stands until a write. Either way the caller keeps
/// the transcript's own judgement: this only ever refines a row, never hides one.
/// </summary>
internal static class WorkBuddyLiveStatus
{
    private sealed record CacheEntry(string Stamp, string Home, Dictionary<string, (string Status, long Activity)> Status, bool Reliable, long RetryAt, bool DbExists);

    private static readonly object Gate = new();
    private static CacheEntry? _cache;

    /// <summary>How long a failed read stays a "no opinion" before another attempt. A store that is merely
    /// locked, or one that cannot be opened, does not change its stamp, so a failure needs its own clock:
    /// it must not be frozen as an authoritative empty table until WorkBuddy happens to write again.
    /// Tests replace the clock and the interval so the wait stays out of the test run.</summary>
    internal static long RetryMs = 5000;
    /// <summary>How far back a store's last_activity_at must be to override a terminal transcript verdict.
    /// A stale "working" row (WorkBuddy closed or crashed) must not pin a session busy for hours and
    /// suppress the finish chime. Only rows whose last_activity_at is within this window of the server
    /// clock are eligible for the override — including rows served from the cache, since the stamp
    /// does not move while WorkBuddy merely idles. The window is wide enough to cover real between-turn
    /// gaps (the transcript is quiet for minutes while the user reads the answer) while still bounding
    /// the stale-row risk to a fixed duration. Tests may shorten this.</summary>
    internal static long OverrideTtlMs = 600_000; // 10 minutes — covers real between-turn gaps (observed ~7.5 min)
    // while bounding stale-row risk after a WorkBuddy crash to a fixed window
    internal static Func<long> Clock = static () => Environment.TickCount64;
    /// <summary>The wall clock the override window is measured against. Split from <see cref="Clock"/>
    /// (which orders cache retries) so a cached row can age out without a store write, and so tests
    /// can move real time deterministically.</summary>
    internal static Func<long> UnixNow = static () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>
    /// The status WorkBuddy records for a session, lower-cased, or null when the store has no opinion.
    /// The whole table is read once and cached against <see cref="WorkBuddyDb.Stamp"/>: WorkBuddy writes
    /// on its own cadence, and a two-second feed must not reopen the database for every transcript.
    /// </summary>
    internal static string? Status(string? homeDir, string sessionId)
    {
        var stamp = WorkBuddyDb.Stamp(homeDir);
        var home = homeDir ?? "";
        (string? Status, long Activity) row = default;
        var found = false;
        lock (Gate)
        {
            var now = Clock();
            // A reliable snapshot stands until WorkBuddy writes. A failed one is only a "no opinion"
            // until RetryAt: never an authoritative empty table, and retried even when the stamp has
            // not moved (unlocking a store writes nothing).
            if (_cache is { } hit && hit.Stamp == stamp && hit.Home == home
                && (hit.Reliable || now < hit.RetryAt))
            {
                // Eligibility is per row and re-checked even on a cache hit: the stamp does
                // not move while WorkBuddy idles, so a cached "working" row must age out on
                // the same wall-clock window as a fresh read applies.
                found = hit.Status.TryGetValue(sessionId, out row);
            }
            else
            {
                var (loaded, reliable, dbExists) = Load(homeDir);
                if (reliable)
                {
                    var entry = new CacheEntry(stamp, home, loaded, true, 0, dbExists);
                    _cache = entry;
                    found = loaded.TryGetValue(sessionId, out row);
                }
                else
                {
                    // Load failed: preserve the previous cache entry's data so a
                    // session that was previously seen as "working" does not suddenly
                    // disappear and trigger a false completion notification. The entry
                    // is marked unreliable so it will be retried after RetryMs.
                    // When the database itself is gone (dbExists false), do not carry
                    // the old data forward: a removed store means no opinion.
                    var data = !dbExists || _cache is null || _cache.Home != home
                        ? loaded
                        : _cache.Status;
                    _cache = new CacheEntry(stamp, home, data, false, now + RetryMs, dbExists);
                    found = data.TryGetValue(sessionId, out row);
                }
            }
        }
        // Reject future timestamps: a clock rollback after WorkBuddy wrote
        // last_activity_at must not let a crashed session remain busy beyond
        // the normal TTL. A future timestamp is rejected entirely; once real
        // time passes it, the row becomes eligible on the next lookup without
        // needing a store write — the SQL includes future rows in the map.
        var wallNow = UnixNow();
        if (found && row.Activity > wallNow) return null;
        return found && row.Activity >= wallNow - OverrideTtlMs ? row.Status : null;
    }

    /// <summary>The map (id to its status with the row's own last_activity_at) and whether it
    /// can be trusted. An absent, locked or unreadable store, or a read
    /// that failed part way through, is unreliable: the caller keeps its transcript's judgement and the
    /// next call retries after the interval. An old WorkBuddy with no status column is a genuine empty
    /// answer and stands until a write, as does a completed SELECT.
    ///
    /// Only rows whose last_activity_at is within <see cref="OverrideTtlMs"/> of the server clock are
    /// included, so a stale "working" row from a closed or crashed WorkBuddy cannot pin a session busy.
    /// Deleted rows (deleted_at &gt; 0) are excluded too. The window is re-applied per call even on
    /// cache hits, so a row ages out without needing a store write.</summary>
    private static (Dictionary<string, (string Status, long Activity)> Map, bool Reliable, bool DbExists) Load(string? homeDir)
    {
        var map = new Dictionary<string, (string, long)>(StringComparer.Ordinal);
        using var con = WorkBuddyDb.Open(homeDir, 1, out var reason);
        if (con is null) return (map, false, reason is WorkBuddyDb.Unavailable.Missing ? false : true);
        var schema = WorkBuddyDb.Probe(con, "sessions", "id", "status", "last_activity_at");
        if (!schema.Usable)
            return (map, schema.Reason is WorkBuddyDb.Unavailable.NoSuchTable or WorkBuddyDb.Unavailable.NoSuchColumn, true);
        try
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT id, status, last_activity_at FROM sessions"
                + " WHERE COALESCE(deleted_at, 0) <= 0"
                + " AND last_activity_at >= $activityCutoff";
            cmd.Parameters.AddWithValue("$activityCutoff", UnixNow() - OverrideTtlMs);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1)) continue;
                var id = reader.GetString(0);
                var status = reader.GetString(1);
                var activity = reader.IsDBNull(2) ? 0L : reader.GetInt64(2);
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(status))
                    map[id] = (status.ToLowerInvariant(), activity);
            }
        }
        catch (SqliteException)
        {
            // A store that moved or locked mid-read: rows read so far are not a whole snapshot.
            // Drop them so a partial answer is never cached as the truth about a session.
            return (new Dictionary<string, (string, long)>(StringComparer.Ordinal), false, true);
        }
        return (map, true, true);
    }

    /// <summary>Drop the cached map. Tests call this so a temporary store from one fixture cannot answer
    /// another; production never needs it (the stamp already invalidates on WorkBuddy's write).</summary>
    internal static void Forget()
    {
        lock (Gate) _cache = null;
    }
}
