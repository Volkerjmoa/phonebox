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
    private sealed record CacheEntry(string Stamp, string Home, Dictionary<string, string> Status, bool Reliable, long RetryAt);

    private static readonly object Gate = new();
    private static CacheEntry? _cache;

    /// <summary>How long a failed read stays a "no opinion" before another attempt. A store that is merely
    /// locked, or one that cannot be opened, does not change its stamp, so a failure needs its own clock:
    /// it must not be frozen as an authoritative empty table until WorkBuddy happens to write again.
    /// Tests replace the clock and the interval so the wait stays out of the test run.</summary>
    internal static long RetryMs = 5000;
    internal static Func<long> Clock = static () => Environment.TickCount64;

    /// <summary>
    /// The status WorkBuddy records for a session, lower-cased, or null when the store has no opinion.
    /// The whole table is read once and cached against <see cref="WorkBuddyDb.Stamp"/>: WorkBuddy writes
    /// on its own cadence, and a two-second feed must not reopen the database for every transcript.
    /// </summary>
    internal static string? Status(string? homeDir, string sessionId) =>
        Status(WorkBuddyDb.Resolver(homeDir), sessionId);

    /// <summary>
    /// The status WorkBuddy records for a session for an edition resolver, lower-cased, or null when the
    /// store has no opinion. The whole table is read once and cached against <see cref="WorkBuddyDb.Stamp"/>:
    /// WorkBuddy writes on its own cadence, and a two-second feed must not reopen the database for every
    /// transcript.
    /// </summary>
    internal static string? Status(IConfigPathResolver resolver, string sessionId)
    {
        var stamp = WorkBuddyDb.Stamp(resolver);
        var root = resolver.DataRoot;
        Dictionary<string, string> map;
        lock (Gate)
        {
            var now = Clock();
            // A reliable snapshot stands until WorkBuddy writes. A failed one is only a "no opinion"
            // until RetryAt: never an authoritative empty table, and retried even when the stamp has
            // not moved (unlocking a store writes nothing).
            if (_cache is { } hit && hit.Stamp == stamp && hit.Home == root
                && (hit.Reliable || now < hit.RetryAt))
            {
                map = hit.Status;
            }
            else
            {
                var (loaded, reliable) = Load(resolver);
                var entry = new CacheEntry(stamp, root, loaded, reliable, reliable ? 0 : now + RetryMs);
                _cache = entry;
                map = entry.Status;
            }
        }
        return map.GetValueOrDefault(sessionId);
    }

    /// <summary>The map and whether it can be trusted. An absent, locked or unreadable store, or a read
    /// that failed part way through, is unreliable: the caller keeps its transcript's judgement and the
    /// next call retries after the interval. An old WorkBuddy with no status column is a genuine empty
    /// answer and stands until a write, as does a completed SELECT.</summary>
    private static (Dictionary<string, string> Map, bool Reliable) Load(IConfigPathResolver resolver)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using var con = WorkBuddyDb.Open(resolver, 2, out _);
        if (con is null) return (map, false);
        var schema = WorkBuddyDb.Probe(con, "sessions", "id", "status");
        if (!schema.Usable)
            return (map, schema.Reason is WorkBuddyDb.Unavailable.NoSuchTable or WorkBuddyDb.Unavailable.NoSuchColumn);
        try
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT id, status FROM sessions";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1)) continue;
                var id = reader.GetString(0);
                var status = reader.GetString(1);
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(status))
                    map[id] = status.ToLowerInvariant();
            }
        }
        catch (SqliteException)
        {
            // A store that moved or locked mid-read: rows read so far are not a whole snapshot.
            // Drop them so a partial answer is never cached as the truth about a session.
            return (new Dictionary<string, string>(StringComparer.Ordinal), false);
        }
        return (map, true);
    }

    /// <summary>Drop the cached map. Tests call this so a temporary store from one fixture cannot answer
    /// another; production never needs it (the stamp already invalidates on WorkBuddy's write).</summary>
    internal static void Forget()
    {
        lock (Gate) _cache = null;
    }
}
