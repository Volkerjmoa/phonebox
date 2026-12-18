using Microsoft.Data.Sqlite;

namespace PhoneBox.Agent;

internal static class CopilotSessions
{
    internal static IReadOnlyList<AgentSession> ReadAll(CopilotConfig cfg, string home, long nowMs,
        Func<IReadOnlyList<WslHomes.Entry>>? running = null, bool isWindows = false, string? tempRoot = null)
    {
        var app = new List<CopilotSessionData>();
        var store = new List<CopilotSessionData>();
        var temp = tempRoot ?? Path.GetTempPath();

        void ReadHome(string sourceHome)
        {
            try
            {
                var path = Path.Combine(sourceHome, ".copilot", "data.db");
                var rows = CopilotDb.ReadApp(path, cfg.ShareSessionTitles, includeArchived: true);
                // shortcut: ReadApp hides lock errors, so empty databases also trigger a snapshot; distinguish errors when its API can report them.
                if (rows.Count == 0 && File.Exists(path))
                {
                    var copy = CopilotDb.Snapshot(path, temp);
                    if (copy is not null)
                    {
                        try
                        {
                            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
                            {
                                DataSource = copy, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 2,
                            }.ToString());
                            conn.Open();
                            CopilotDb.TableExists(conn, "sessions");
                            rows = CopilotDb.ReadApp(copy, cfg.ShareSessionTitles, includeArchived: true);
                        }
                        finally
                        {
                            try { Directory.Delete(Path.GetDirectoryName(copy)!, true); }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        }
                    }
                }
                app.AddRange(rows);
            }
            catch (Exception) { }
            try { store.AddRange(CopilotDb.ReadStoreSnapshot(Path.Combine(sourceHome, ".copilot", "session-store.db"), temp, cfg.ShareSessionTitles)); }
            catch (Exception) { }
        }

        ReadHome(home);
        if (isWindows && cfg.WatchWsl)
        {
            try
            {
                foreach (var entry in CopilotDb.RunningForCopilot(running ?? (() => WslHomes.Running()))) ReadHome(entry.Home);
            }
            catch (Exception) { }
        }
        return Merge(app, store, cfg.ShareSessionTitles, nowMs);
    }

    internal static IReadOnlyList<AgentSession> Merge(IReadOnlyList<CopilotSessionData> app,
        IReadOnlyList<CopilotSessionData> store, bool shareTitles, long nowMs)
    {
        var sessions = new Dictionary<string, CopilotSessionData>(StringComparer.Ordinal);
        foreach (var row in app.Concat(store)) sessions.TryAdd(row.Id, row);
        return sessions.Values.Where(row => !row.Archived)
            .OrderByDescending(row => row.IsRunning || row.LastActivity == "agent_asking")
            .ThenByDescending(row => row.UpdatedAtMs)
            .Take(10).Select(row => Project(row, shareTitles)).ToArray();
    }

    internal static AgentSession Project(CopilotSessionData data, bool shareTitles)
    {
        var cwd = data.Cwd?.TrimEnd('/', '\\');
        var basename = cwd is null ? null : cwd[(cwd.LastIndexOfAny(['/', '\\']) + 1)..];
        var project = new[] { data.Project, data.WorkspaceName, basename }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "";
        var name = shareTitles && !string.IsNullOrWhiteSpace(data.Title) ? data.Title :
            string.IsNullOrWhiteSpace(project) ? "Copilot" : project;
        var waiting = !data.IsRunning && data.LastActivity == "agent_asking";
        var context = data.ContextTokens is { } tokens && data.ContextLimit is > 0
            ? Math.Clamp((double)tokens / data.ContextLimit.Value * 100, 0, 100) : (double?)null;
        return new AgentSession("copilot:" + data.Id, "copilot", name, project,
            data.IsRunning ? "busy" : waiting ? "waiting" : "idle", waiting ? "question" : null,
            data.LastActivityAtMs ?? data.UpdatedAtMs, data.CreatedAtMs, Model: data.Model,
            TotalTokens: data.InputTokens is null && data.OutputTokens is null ? null : (data.InputTokens ?? 0) + (data.OutputTokens ?? 0),
            Title: shareTitles ? data.Title : null, ContextPercent: context);
    }
}
