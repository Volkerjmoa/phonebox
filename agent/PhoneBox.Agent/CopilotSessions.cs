namespace PhoneBox.Agent;

internal static class CopilotSessions
{
    internal sealed class StoreCache
    {
        private readonly record struct Stamp(long DbTicks, long DbLength, long WalTicks, long WalLength);
        private sealed record Entry(Stamp Stamp, bool Store, bool Titles, IReadOnlyList<CopilotSessionData> Rows);
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

        internal void Clear() => _entries.Clear();

        internal void HideTitles()
        {
            foreach (var (path, entry) in _entries.ToArray())
                _entries[path] = entry with { Titles = false, Rows = entry.Rows.Select(row => row with { Title = null }).ToArray() };
        }

        internal void Retain(IReadOnlySet<string> keep)
        {
            foreach (var path in _entries.Keys.Where(path => !keep.Contains(path)).ToArray()) _entries.Remove(path);
        }

        internal CopilotSourceRead Read(string path, string temp, bool store, bool includeTitle)
        {
            var before = StampOf(path);
            if (_entries.TryGetValue(path, out var hit) && hit.Store == store && hit.Titles == includeTitle && hit.Stamp == before)
                return new(hit.Rows, true);
            var result = store ? CopilotDb.ReadStoreSource(path, temp, includeTitle) : CopilotDb.ReadAppSource(path, temp, includeTitle);
            if (!result.Available) { _entries.Remove(path); return result; }
            var after = StampOf(path);
            if (after == before) _entries[path] = new Entry(before, store, includeTitle, result.Rows);
            else _entries.Remove(path);
            return result;
        }

        private static Stamp StampOf(string path)
        {
            var db = new FileInfo(path);
            var wal = new FileInfo(path + "-wal");
            return new Stamp(db.Exists ? db.LastWriteTimeUtc.Ticks : 0, db.Exists ? db.Length : -1,
                wal.Exists ? wal.LastWriteTimeUtc.Ticks : 0, wal.Exists ? wal.Length : -1);
        }
    }

    internal static IReadOnlyList<AgentSession> ReadAll(CopilotConfig cfg, string home,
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
        var keepPaths = new HashSet<string>(StringComparer.Ordinal);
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
            try
            {
                var appPath = Path.Combine(sourceHome, ".copilot", "data.db");
                var storePath = Path.Combine(sourceHome, ".copilot", "session-store.db");
                var hasAppFile = File.Exists(appPath);
                if (hasAppFile) keepPaths.Add(appPath);
                var appRead = hasAppFile
                    ? (cache is null ? CopilotDb.ReadAppSource(appPath, temp, cfg.ShareSessionTitles)
                        : cache.Read(appPath, temp, store: false, cfg.ShareSessionTitles))
                    : new CopilotSourceRead([], true);
                if (!appRead.Available)
                {
                    // The app database is the archive authority. Without it, a store row could resurrect an
                    // archived session; leave this home's rows out until the app database can be read again.
                    continue;
                }
                app.AddRange(appRead.Rows);
                if (!File.Exists(storePath)) continue;
                keepPaths.Add(storePath);
                var storeRead = cache is null ? CopilotDb.ReadStoreSource(storePath, temp, cfg.ShareSessionTitles)
                    : cache.Read(storePath, temp, store: true, cfg.ShareSessionTitles);
                if (storeRead.Available) store.AddRange(storeRead.Rows);
            }
            catch (Exception) { /* one unreadable home must not stop the other sources */ }
        }
        cache?.Retain(keepPaths);
        return Merge(app, store, cfg.ShareSessionTitles);
    }

    internal static IReadOnlyList<AgentSession> Merge(IReadOnlyList<CopilotSessionData> app,
        IReadOnlyList<CopilotSessionData> store, bool shareTitles)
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
