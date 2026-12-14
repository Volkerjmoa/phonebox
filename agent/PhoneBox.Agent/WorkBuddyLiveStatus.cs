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
/// is missing, locked, old (no status column) or unreadable answers null ("no opinion"), so the caller
/// keeps the transcript's own judgement: this only ever refines a row, never hides one.
/// </summary>
internal static class WorkBuddyLiveStatus
{
    private sealed record CacheEntry(string Stamp, string Home, Dictionary<string, string> Status);

    private static readonly object Gate = new();
    private static CacheEntry? _cache;

    /// <summary>
    /// The status WorkBuddy records for a session, lower-cased, or null when the store has no opinion.
    /// The whole table is read once and cached against <see cref="WorkBuddyDb.Stamp"/>: WorkBuddy writes
    /// on its own cadence, and a two-second feed must not reopen the database for every transcript.
    /// </summary>
    internal static string? Status(string? homeDir, string sessionId)
    {
        var stamp = WorkBuddyDb.Stamp(homeDir);
        var home = homeDir ?? "";
        CacheEntry entry;
        lock (Gate)
        {
            if (_cache is { } hit && hit.Stamp == stamp && hit.Home == home)
                entry = hit;
            else
            {
                entry = new CacheEntry(stamp, home, Load(homeDir));
                _cache = entry;
            }
        }
        return entry.Status.GetValueOrDefault(sessionId);
    }

    private static Dictionary<string, string> Load(string? homeDir)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using var con = WorkBuddyDb.Open(homeDir, 2, out _);
        if (con is null) return map;
        // An older WorkBuddy without these columns is a normal "no opinion", not an error.
        if (!WorkBuddyDb.Probe(con, "sessions", "id", "status").Usable) return map;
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
        catch (SqliteException) { /* a store that moved or locked mid-read: keep the caller's judgement */ }
        return map;
    }

    /// <summary>Drop the cached map. Tests call this so a temporary store from one fixture cannot answer
    /// another; production never needs it (the stamp already invalidates on WorkBuddy's write).</summary>
    internal static void Forget()
    {
        lock (Gate) _cache = null;
    }
}
