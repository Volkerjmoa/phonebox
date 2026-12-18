namespace PhoneBox.Agent;

internal static class CopilotSessions
{
    internal sealed class StoreCache
    {
        private readonly Dictionary<string, (long At, IReadOnlyList<CopilotSessionData> Rows)> _entries = new(StringComparer.Ordinal);

        internal void Clear() => _entries.Clear();

        internal void HideTitles()
        {
            foreach (var (path, entry) in _entries.ToArray())
                _entries[path] = (entry.At, entry.Rows.Select(row => row with { Title = null }).ToArray());
        }

        internal void Retain(IReadOnlySet<string> keep)
        {
            foreach (var path in _entries.Keys.Where(path => !keep.Contains(path)).ToArray()) _entries.Remove(path);
        }

        internal CopilotSourceRead Read(string path, string temp, bool includeTitle, long nowMs)
        {
            if (_entries.TryGetValue(path, out var entry) && nowMs >= entry.At && nowMs - entry.At < 30_000)
                return new(entry.Rows, true);
            var result = CopilotDb.ReadStoreSource(path, temp, includeTitle);
            if (result.Available) _entries[path] = (nowMs, result.Rows);
            else _entries.Remove(path);
            return result;
        }
    }

    internal static IReadOnlyList<AgentSession> ReadAll(CopilotConfig cfg, string home, long nowMs,
        Func<IReadOnlyList<WslHomes.Entry>>? running = null, bool isWindows = false, string? tempRoot = null, StoreCache? cache = null)
    {
        if (!cfg.Sessions && !(isWindows && cfg.WatchWsl))
        {
            cache?.Clear();
            return [];
        }
        if (!cfg.ShareSessionTitles) cache?.HideTitles();
        var app = new List<CopilotSessionData>();
        var store = new List<CopilotSessionData>();
        var temp = tempRoot ?? Path.GetTempPath();
        var keepStorePaths = new HashSet<string>(StringComparer.Ordinal);
        var homes = new List<string>();
        if (cfg.Sessions) homes.Add(home);
        if (isWindows && cfg.WatchWsl)
        {
            try
            {
                foreach (var entry in CopilotDb.RunningForCopilot(running ?? (() => WslHomes.Running())))
                    homes.Add(entry.Home);
            }
            catch (Exception) { }
        }
        foreach (var sourceHome in homes.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var appPath = Path.Combine(sourceHome, ".copilot", "data.db");
            var storePath = Path.Combine(sourceHome, ".copilot", "session-store.db");
            var hasAppFile = File.Exists(appPath);
            var appRead = hasAppFile ? CopilotDb.ReadAppSource(appPath, temp, cfg.ShareSessionTitles) : new CopilotSourceRead([], true);
            if (!appRead.Available)
            {
                // The app database is the archive authority. Without it, a store row could resurrect an
                // archived session; leave this home's rows out until the app database can be read again.
                continue;
            }
            app.AddRange(appRead.Rows);
            if (!File.Exists(storePath)) continue;
            keepStorePaths.Add(storePath);
            var storeRead = cache is null ? CopilotDb.ReadStoreSource(storePath, temp, cfg.ShareSessionTitles)
                : cache.Read(storePath, temp, cfg.ShareSessionTitles, nowMs);
            if (storeRead.Available) store.AddRange(storeRead.Rows);
        }
        cache?.Retain(keepStorePaths);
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
