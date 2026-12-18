using System.Globalization;
using Microsoft.Data.Sqlite;

namespace PhoneBox.Agent;

internal sealed record CopilotSessionData(string Id, string? Title, string? Cwd, string? Project, string? WorkspaceName, string? Model, long CreatedAtMs, long UpdatedAtMs, bool IsRunning, string? LastActivity, long? LastActivityAtMs, long? InputTokens, long? OutputTokens, long? ContextTokens, long? ContextLimit, bool Archived);

internal static class CopilotDb
{
    internal static IReadOnlyList<CopilotSessionData> ReadApp(string dbPath, bool includeTitle, bool includeArchived = false) => Read(dbPath, includeTitle, false, includeArchived);
    internal static IReadOnlyList<CopilotSessionData> ReadStore(string dbPath, bool includeTitle) => Read(dbPath, includeTitle, true);

    internal static string? Snapshot(string sourceDbPath, string tempRoot)
    {
        string? directory = null;
        try
        {
            if (!File.Exists(sourceDbPath)) return null;
            directory = Path.Combine(tempRoot, "pb-copilot-" + Guid.NewGuid().ToString("N"));
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
            else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var copy = Path.Combine(directory, Path.GetFileName(sourceDbPath));
            // shortcut: sequential copies can race source writes, use an atomic snapshot when available.
            CopySnapshotFile(sourceDbPath, copy);
            foreach (var suffix in new[] { "-wal", "-shm" })
                if (File.Exists(sourceDbPath + suffix)) CopySnapshotFile(sourceDbPath + suffix, copy + suffix);
            return copy;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (directory is not null) DeleteSnapshot(directory);
            return null;
        }
    }

    private static void CopySnapshotFile(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = AppPaths.CreateNewPrivate(destination);
        input.CopyTo(output);
    }

    internal static IReadOnlyList<CopilotSessionData> ReadStoreSnapshot(string sourceDbPath, string tempRoot, bool includeTitle)
    {
        var copy = Snapshot(sourceDbPath, tempRoot);
        if (copy is null) return [];
        try
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = copy, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 2,
            }.ToString());
            conn.Open();
            TableExists(conn, "sessions");
            return ReadStore(copy, includeTitle);
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException) { return []; }
        finally { DeleteSnapshot(Path.GetDirectoryName(copy)!); }
    }

    private static void DeleteSnapshot(string directory)
    {
        try { Directory.Delete(directory, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static IReadOnlyList<WslHomes.Entry> RunningForCopilot(Func<IReadOnlyList<WslHomes.Entry>> running) =>
        running().Where(entry => !string.IsNullOrWhiteSpace(entry.Home))
            .DistinctBy(entry => entry.Distro, StringComparer.OrdinalIgnoreCase).Take(8).ToArray();

    internal static bool TableExists(SqliteConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$table LIMIT 1";
        cmd.Parameters.AddWithValue("$table", table);
        return cmd.ExecuteScalar() is not null;
    }

    internal static IReadOnlySet<string> Columns(SqliteConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM pragma_table_info($table)";
        cmd.Parameters.AddWithValue("$table", table);
        using var reader = cmd.ExecuteReader();
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read()) columns.Add(reader.GetString(0));
        return columns;
    }

    private static IReadOnlyList<CopilotSessionData> Read(string path, bool includeTitle, bool store, bool includeArchived = false)
    {
        if (!File.Exists(path)) return [];
        try
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Private,
                Pooling = false, DefaultTimeout = 2,
            }.ToString());
            conn.Open();
            using (var readOnly = conn.CreateCommand())
            {
                readOnly.CommandText = "PRAGMA query_only = 1";
                readOnly.ExecuteNonQuery();
            }
            if (!TableExists(conn, "sessions")) return [];
            var sessions = Columns(conn, "sessions");
            if (!sessions.Contains("id")) return [];
            string Session(string name) => sessions.Contains(name) ? $"s.\"{name}\"" : "NULL";
            var workspace = !store && TableExists(conn, "workspaces") ? Columns(conn, "workspaces") : new HashSet<string>();
            var projects = !store && TableExists(conn, "projects") ? Columns(conn, "projects") : new HashSet<string>();
            var activity = !store && TableExists(conn, "activity_items") ? Columns(conn, "activity_items") : new HashSet<string>();
            var usage = store && TableExists(conn, "assistant_usage_events") ? Columns(conn, "assistant_usage_events") : new HashSet<string>();

            string Workspace(string expression) => workspace.Contains("session_id")
                ? $"(SELECT {expression} FROM workspaces w WHERE w.session_id=s.id LIMIT 1)" : "NULL";
            var workspaceName = workspace.Contains("name") ? Workspace("w.name") : "NULL";
            var workspacePath = workspace.Contains("source_path") ? Workspace("w.source_path") : "NULL";
            var projectJoin = workspace.Contains("project_id") && projects.Contains("id");
            string Project(string column) => projectJoin && projects.Contains(column)
                ? Workspace($"(SELECT p.\"{column}\" FROM projects p WHERE p.id=w.project_id LIMIT 1)") : "NULL";
            var hasActivity = activity.Contains("session_id") && (activity.Contains("activity_type") || activity.Contains("created_at"));
            string Activity(string column) => hasActivity && activity.Contains(column) ? $"a.\"{column}\"" : "NULL";
            string UsageSum(string column) => usage.Contains("session_id") && usage.Contains(column)
                ? $"(SELECT SUM(u.\"{column}\") FROM assistant_usage_events u WHERE u.session_id=s.id)" : "NULL";
            var usageModel = usage.Contains("session_id") && usage.Contains("model")
                ? "(SELECT u.model FROM assistant_usage_events u WHERE u.session_id=s.id AND u.model IS NOT NULL AND trim(u.model) <> ''" +
                  (usage.Contains("created_at") ? " ORDER BY julianday(u.created_at) DESC" : "") + " LIMIT 1)" : "NULL";
            var usageTime = usage.Contains("session_id") && usage.Contains("created_at")
                ? "(SELECT u.created_at FROM assistant_usage_events u WHERE u.session_id=s.id ORDER BY julianday(u.created_at) DESC LIMIT 1)" : "NULL";
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                {(hasActivity ? $"WITH latest_activity AS (SELECT session_id, {(activity.Contains("activity_type") ? "activity_type" : "NULL AS activity_type")}, {(activity.Contains("created_at") ? "created_at" : "NULL AS created_at")}, ROW_NUMBER() OVER (PARTITION BY session_id ORDER BY {(activity.Contains("created_at") ? "julianday(created_at) DESC" : "1")}) AS rn FROM activity_items)" : "")}
                SELECT s.id, {(includeTitle ? Session(store ? "summary" : "title") : "NULL")},
                    COALESCE({Session("cwd")}, {workspacePath}, {Project("main_repo_path")}),
                    {Project("name")}, {workspaceName}, {(store ? usageModel : Session("model"))},
                    {Session("created_at")}, {Session("updated_at")}, {Session("is_running")},
                    {Activity("activity_type")}, {Activity("created_at")},
                    {(store ? UsageSum("input_tokens") : Session("total_input_tokens"))},
                    {(store ? UsageSum("output_tokens") : Session("total_output_tokens"))},
                    {Session("context_current_tokens")}, {Session("context_input_token_limit")},
                    {(store ? usageTime : "NULL")}, ({Session("archived_at")} IS NOT NULL)
                FROM sessions s {(hasActivity ? "LEFT JOIN latest_activity a ON a.session_id=s.id AND a.rn=1" : "")} {(!includeArchived && sessions.Contains("archived_at") ? "WHERE s.archived_at IS NULL" : "")}
                """;
            using var r = cmd.ExecuteReader();
            var rows = new List<CopilotSessionData>();
            while (r.Read())
            {
                if (Text(r, 0) is not { Length: > 0 } id) continue;
                var updated = Time(Text(r, 7)) ?? 0;
                if (Time(Text(r, 15)) is { } usageUpdated) updated = Math.Max(updated, usageUpdated);
                rows.Add(new CopilotSessionData(id, Text(r, 1), Text(r, 2), Text(r, 3), Text(r, 4), Text(r, 5),
                    Time(Text(r, 6)) ?? 0, updated, Number(r, 8) == 1, Text(r, 9), Time(Text(r, 10)),
                    Number(r, 11), Number(r, 12), Number(r, 13), Number(r, 14), Number(r, 16) == 1));
            }
            return rows;
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException) { return []; }
    }

    private static string? Text(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal).ToString();
    private static long? Number(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null
        : long.TryParse(reader.GetValue(ordinal).ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    private static long? Time(string? value) => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
        ? date.ToUnixTimeMilliseconds() : null;
}
