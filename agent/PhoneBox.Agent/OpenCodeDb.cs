using Microsoft.Data.Sqlite;

namespace PhoneBox.Agent;

/// <summary>
/// OpenCode sessions straight from OpenCode's own database ($XDG_DATA_HOME/opencode/opencode.db, by default
/// ~/.local/share/opencode/opencode.db), for the common case where OpenCode runs as a terminal app with no background
/// service to ask (see <see cref="OpenCodeSessions"/> for that one). The database is opened read-only and only two
/// tables are touched: the session table's metadata columns (folder, model, token counters, times; the title only
/// while titles are shared) and, per recent session, the role / finish / error / completed fields of its newest message,
/// picked out with json_extract so no message content is read. Accounts, credentials, prompts and replies in the same
/// file are never selected.
/// </summary>
internal static class OpenCodeDb
{
    private const int Hours = 3;
    private const int MaxSessions = 50;
    // an unfinished turn with no write for this long is a crashed or killed OpenCode, not a working one
    private const long StaleBusyMs = 10 * 60_000;
    // the stamps of the database files are re-checked every poll; with no write, the rows are re-read at most this often
    // (so busy rows still go stale and old ones still drop out)
    private const long MaxCacheMs = 15_000;

    private static readonly object CacheLock = new();
    private static (string Path, DateTime Db, DateTime Wal, long WalLength, bool Titles, long ReadAt, List<AgentSession> Rows)? _cache;

    /// <summary>Where OpenCode keeps its database on this computer (XDG_DATA_HOME wins, as OpenCode itself uses it).</summary>
    internal static string DefaultPath()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var root = !string.IsNullOrEmpty(xdg) ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(root, "opencode", "opencode.db");
    }

    /// <summary>The recent top-level sessions in the database, newest first; nothing when the file is missing.</summary>
    internal static List<AgentSession> Read(string? path = null, bool titles = false, long? nowMs = null)
    {
        path ??= DefaultPath();
        var db = new FileInfo(path);
        if (!db.Exists) return [];
        var wal = new FileInfo(path + "-wal");
        var now = nowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var walWritten = wal.Exists ? wal.LastWriteTimeUtc : DateTime.MinValue;
        var walLength = wal.Exists ? wal.Length : -1;
        lock (CacheLock)
        {
            if (_cache is { } c && c.Path == path && c.Db == db.LastWriteTimeUtc && c.Wal == walWritten
                && c.WalLength == walLength && c.Titles == titles && now - c.ReadAt < MaxCacheMs && now >= c.ReadAt)
                return [.. c.Rows];
        }
        var rows = Query(path, titles, now);
        lock (CacheLock) _cache = (path, db.LastWriteTimeUtc, walWritten, walLength, titles, now, rows);
        return [.. rows];
    }

    /// <summary>For tests: forget the last read.</summary>
    internal static void ClearCache() { lock (CacheLock) _cache = null; }

    private const string Sql = """
        SELECT s.id, s.directory, CASE WHEN $titles THEN s.title END, s.model,
               s.time_created, s.time_updated, s.time_compacting,
               s.tokens_input, s.tokens_output, s.tokens_reasoning, s.tokens_cache_read, s.tokens_cache_write,
               m.role, m.completed, m.finish, m.error, m.updated
        FROM session s
        LEFT JOIN (
            SELECT session_id,
                   json_extract(data, '$.role') AS role,
                   json_extract(data, '$.time.completed') AS completed,
                   json_extract(data, '$.finish') AS finish,
                   json_extract(data, '$.error.name') AS error,
                   time_updated AS updated,
                   ROW_NUMBER() OVER (PARTITION BY session_id ORDER BY time_created DESC, id DESC) AS n
            FROM message
            WHERE session_id IN (SELECT id FROM session WHERE parent_id IS NULL AND time_updated >= $since)
        ) m ON m.session_id = s.id AND m.n = 1
        WHERE s.parent_id IS NULL AND s.time_archived IS NULL AND s.time_updated >= $since
        ORDER BY s.time_updated DESC
        LIMIT 50
        """;

    private static List<AgentSession> Query(string path, bool titles, long now)
    {
        var list = new List<AgentSession>();
        // the database belongs to OpenCode: this handle never writes, migrates or checkpoints it
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 2,
        }.ToString());
        connection.Open();
        using (var readOnly = connection.CreateCommand())
        {
            readOnly.CommandText = "PRAGMA query_only = 1;";
            readOnly.ExecuteNonQuery();
        }
        using var cmd = connection.CreateCommand();
        cmd.CommandText = Sql;
        cmd.Parameters.AddWithValue("$since", now - Hours * 3600_000L);
        cmd.Parameters.AddWithValue("$titles", titles ? 1 : 0);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (Str(r, 0) is not { } id || Long(r, 5) is not { } updated) continue;
            var directory = Str(r, 1);
            var project = Path.GetFileName((directory ?? "").TrimEnd('\\', '/'));
            if (project.Length == 0) project = "opencode";
            var title = titles && Str(r, 2) is { } raw && raw.Trim().Length > 0 ? raw.Trim() : null;
            if (title is { Length: > SessionMonitor.MaxTitleChars }) title = title[..SessionMonitor.MaxTitleChars];

            var role = Str(r, 12);
            var completed = Long(r, 13);
            var finish = Str(r, 14);
            var error = Str(r, 15);
            var lastWrite = Math.Max(updated, Long(r, 16) ?? 0);
            var compacting = Long(r, 6);
            // a turn is running while the newest message is the user's (no reply yet) or an assistant reply that has
            // neither completed nor failed, or one that stopped only to run tools (the next step follows); a compaction
            // that is newer than the last write is work too
            var unfinished = role == "user"
                || (role == "assistant" && error is null && (completed is null || finish == "tool-calls"));
            var busy = (unfinished || compacting is long c && c >= lastWrite) && now - lastWrite < StaleBusyMs;
            var outcome = busy ? null
                : error is "MessageAbortedError" ? "aborted"
                : error is not null ? "failed"
                : role == "assistant" && completed is not null && finish != "tool-calls" ? "completed"
                : null;

            long input = Long(r, 7) ?? 0, output = Long(r, 8) ?? 0, reasoning = Long(r, 9) ?? 0;
            long cacheRead = Long(r, 10) ?? 0, cacheWrite = Long(r, 11) ?? 0;
            list.Add(new AgentSession(
                Id: "opencode:" + id,
                Tool: "opencode",
                Name: title ?? OpenCodeSessions.ShortId(id),
                Project: project,
                Status: busy ? "busy" : "idle",
                WaitingFor: null,
                Since: updated,
                StartedAt: Long(r, 4) ?? updated,
                Model: ModelId(Str(r, 3)),
                TotalTokens: input + output + cacheRead + cacheWrite,
                InputTokens: input,
                OutputTokens: output,
                CachedInputTokens: cacheRead,
                ReasoningTokens: reasoning,
                Outcome: outcome,
                Title: title));
        }
        return list.Take(MaxSessions).ToList();
    }

    private static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetValue(i)?.ToString();
    private static long? Long(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetValue(i) is long n ? n : r.GetValue(i) is double d ? (long)d : null;

    // the model column is JSON: {"id":"…","providerID":"…","variant":"…"}
    private static string? ModelId(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && doc.RootElement.TryGetProperty("id", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String
                ? v.GetString() : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }
}
