using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// What WorkBuddy did today, as four numbers. Counts only: a task's subject and a changed file's path both say
/// what someone is working on, and this line is drawn before anyone asks for it — so no name and no folder leaves
/// this computer. There is no failure figure either: a task file carries only pending | in_progress | completed,
/// so a "failed" count would be a number nothing on disk supports.
/// </summary>
/// <param name="TasksDone">Tasks that reached "completed" today, capped at <see cref="WorkBuddyDaily.MaxShown"/>.</param>
/// <param name="Files">Files a turn changed today, capped at <see cref="WorkBuddyDaily.MaxShown"/>.</param>
/// <param name="Additions">Lines added today.</param>
/// <param name="Deletions">Lines removed today.</param>
public readonly record struct WorkBuddyToday(int TasksDone, int Files, long Additions, long Deletions);

/// <summary>
/// Adds up the two folders WorkBuddy already writes — ~/.workbuddy/tasks and ~/.workbuddy/changes-index — over one
/// local day. Kept apart from <see cref="WorkBuddyTasks"/> and <see cref="WorkBuddyChanges"/> because those answer
/// per chat and this answers for the whole machine: a day's totals need every chat's list, not one row's.
/// </summary>
public static class WorkBuddyDaily
{
    private static readonly object Gate = new();

    // WorkFeed.Build runs every other second on the live stream, and one walk here reads 275 task files plus every
    // changes-index record — 2 MB on a real home. The answer is held per home until the day rolls over, a folder
    // moves, or this much time passes: one walk every half minute instead of one every two seconds. Keyed by home
    // like WorkBuddyTasks.Teams, since a caller may point at another one (a WSL home, a test's temporary folder).
    private static readonly TimeSpan Rescan = TimeSpan.FromSeconds(30);
    private static readonly Dictionary<string, Reading> Cache = new(StringComparer.OrdinalIgnoreCase);

    // Per-file parse cache, the same stamp WorkBuddyChanges keeps: a task or change file whose write time and
    // length have not moved since the last read is not parsed again. A home holds one file per chat it ever ran;
    // a thousand chat folders is not one machine's history, it is a runaway, so the oldest entry is dropped.
    private static readonly Dictionary<string, FileCached> FileCache = new(StringComparer.Ordinal);
    private static readonly Queue<(string Path, long Ticks)> Order = new();
    private const long MaxRecordBytes = 4 * 1024 * 1024;
    private const int MaxCachedFiles = 512;

    /// <summary>The cap the card shows as "40+": a day with more files than this is not worth counting exactly.</summary>
    public const int MaxShown = 40;

    private sealed record Reading(DateTime Day, string Stamp, long ReadAt, WorkBuddyToday Value);
    private sealed record FileCached(DateTime Day, long Ticks, long Length, int Tasks, int Files, long Additions, long Deletions);

    /// <summary>The totals for the day <paramref name="now"/> falls on, read from this machine's own clock.
    /// Reads both the CN edition (~/.workbuddy) and the Global edition (~/.workbuddy-ai) and merges their
    /// counts, so a user running both editions sees one combined today card.</summary>
    public static WorkBuddyToday Read(string? homeDir = null, DateTime? now = null)
    {
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0) return default;
        var day = (now ?? DateTime.Now).Date;
        // Both editions: CN (~/.workbuddy) and Global (~/.workbuddy-ai). A user running both sees one
        // combined card; a single-edition user reads only their own folder (the missing one returns zero).
        var editions = new[] {
            (Tasks: Path.Combine(home, ".workbuddy", "tasks"), Changes: Path.Combine(home, ".workbuddy", "changes-index")),
            (Tasks: Path.Combine(home, ".workbuddy-ai", "tasks"), Changes: Path.Combine(home, ".workbuddy-ai", "changes-index")),
        };
        // two stats per edition, cheap enough to do on every frame: this is what lets the first task of a chat that just
        // started show up before Rescan is out
        var stamp = string.Join("|", editions.Select(e => Moved(e.Tasks) + "|" + Moved(e.Changes)));
        var at = DateTime.UtcNow.Ticks;
        lock (Gate)
        {
            if (Cache.TryGetValue(home, out var hit) && hit.Day == day && hit.Stamp == stamp
                && at - hit.ReadAt < Rescan.Ticks) return hit.Value;
            var value = Count(editions, day);
            Cache[home] = new Reading(day, stamp, at, value);
            return value;
        }
    }

    private static WorkBuddyToday Count((string Tasks, string Changes)[] editions, DateTime day)
    {
        var start = Midnight(day);
        var end = Midnight(day.AddDays(1));
        var totalTasks = 0;
        var totalFiles = 0;
        long totalAdditions = 0;
        long totalDeletions = 0;
        foreach (var (tasks, changes) in editions)
        {
            totalTasks += TasksDoneBetween(tasks, start, end, day);
            var (files, additions, deletions) = ChangesBetween(changes, start, end, day);
            totalFiles += files;
            totalAdditions += additions;
            totalDeletions += deletions;
        }
        // a day with more files than this is not worth counting exactly: the card says 40+
        return new WorkBuddyToday(Math.Min(totalTasks, MaxShown), Math.Min(totalFiles, MaxShown), totalAdditions, totalDeletions);
    }

    /// <summary>
    /// Midnight on this machine, as epoch milliseconds. "Today" is the day the person holding the phone is in: a
    /// turn run at 00:30 belongs to the day the card puts it under, not to whichever UTC day the record lands in.
    /// The offset is asked of the local zone rather than assumed, so the two midnights of a DST change are the real
    /// ones and not 24 fixed hours.
    /// </summary>
    private static long Midnight(DateTime local) =>
        new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUnixTimeMilliseconds();

    private static int TasksDoneBetween(string root, long start, long end, DateTime day)
    {
        string[] chats;
        // no tasks folder at all means WorkBuddy never ran here: a definite zero, not a failure to report upwards
        try { chats = Directory.GetDirectories(root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { return 0; }
        var done = 0;
        foreach (var chat in chats)
        {
            string[] files;
            // a chat folder removed between the listing and this read is that same "no list"; it must not cost the
            // other fifty chats their tasks
            try { files = Directory.GetFiles(chat, "*.json"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { continue; }
            foreach (var file in files)
            {
                FileInfo info;
                try
                {
                    info = new FileInfo(file);
                    // a task file last written before midnight cannot hold today's completion: one stat skips it
                    if (info.LastWriteTimeUtc < day) continue;
                    // above the cap the counts are not worth the walk, the same rule WorkBuddyChanges reads by
                    if (info.Length > MaxRecordBytes) continue;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                var ticks = info.LastWriteTimeUtc.Ticks;
                var length = info.Length;
                lock (Gate)
                {
                    // the length rides along with the time: a filesystem with coarse timestamps can land two writes
                    // in the same tick, and an edited record of the same length is rare but a rewritten one is not
                    if (FileCache.TryGetValue(file, out var hit) && hit.Day == day && hit.Ticks == ticks && hit.Length == length)
                    {
                        done += hit.Tasks;
                        continue;
                    }
                }
                var tasks = CountTaskFile(file, start, end);
                lock (Gate)
                {
                    if (!FileCache.ContainsKey(file)) Evict();
                    FileCache[file] = new FileCached(day, ticks, length, tasks, 0, 0, 0);
                    Order.Enqueue((file, ticks));
                    if (Order.Count > MaxCachedFiles * 4) Prune();
                }
                done += tasks;
            }
        }
        return done;
    }

    private static int CountTaskFile(string file, long start, long end)
    {
        // one task caught mid-write must not zero the whole day
        JsonDocument doc;
        try { doc = JsonDocument.Parse(File.ReadAllBytes(file)); }
        catch { return 0; }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return 0;
            // "completed" alone is not enough: a task finished last week still says completed, and only the
            // last write tells today's apart from it
            if (Str(doc.RootElement, "status") != "completed") return 0;
            var at = Num(doc.RootElement, "updatedAt");
            return at >= start && at < end ? 1 : 0;
        }
    }

    private static (int Files, long Additions, long Deletions) ChangesBetween(string root, long start, long end, DateTime day)
    {
        string[] records;
        try { records = Directory.GetFiles(root, "*.json"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { return (0, 0, 0); }
        var files = 0;
        long additions = 0;
        long deletions = 0;
        foreach (var record in records)
        {
            FileInfo info;
            try
            {
                info = new FileInfo(record);
                // a record last written before midnight cannot hold today's changes: one stat skips it
                if (info.LastWriteTimeUtc < day) continue;
                if (info.Length > MaxRecordBytes) continue;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            var ticks = info.LastWriteTimeUtc.Ticks;
            var length = info.Length;
            lock (Gate)
            {
                if (FileCache.TryGetValue(record, out var hit) && hit.Day == day && hit.Ticks == ticks && hit.Length == length)
                {
                    files += hit.Files;
                    additions += hit.Additions;
                    deletions += hit.Deletions;
                    continue;
                }
            }
            var (f, a, d) = CountChangeFile(record, start, end);
            lock (Gate)
            {
                if (!FileCache.ContainsKey(record)) Evict();
                FileCache[record] = new FileCached(day, ticks, length, 0, f, a, d);
                Order.Enqueue((record, ticks));
                if (Order.Count > MaxCachedFiles * 4) Prune();
            }
            files += f;
            additions += a;
            deletions += d;
        }
        return (files, additions, deletions);
    }

    private static (int Files, long Additions, long Deletions) CountChangeFile(string record, long start, long end)
    {
        // one record being rewritten must not cost the rest of the day its totals
        JsonDocument doc;
        try { doc = JsonDocument.Parse(File.ReadAllBytes(record)); }
        catch { return (0, 0, 0); }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (0, 0, 0);
            if (!doc.RootElement.TryGetProperty("changes", out var entries) || entries.ValueKind != JsonValueKind.Array) return (0, 0, 0);
            var files = 0;
            long additions = 0;
            long deletions = 0;
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var at = Num(entry, "createdAt");
                if (at < start || at >= end) continue;
                var count = (int)Math.Min(int.MaxValue, Num(entry, "fileCount"));
                var add = Num(entry, "additions");
                var del = Num(entry, "deletions");
                // the totals the tool wrote win, but zero is not a total: an entry that predates the fields, or
                // one whose sums did not survive, still contributes what its own file list says (the same rule
                // WorkBuddyChanges reads a single turn by)
                if (count <= 0 || add <= 0 || del <= 0)
                {
                    var (listed, listedAdd, listedDel) = SumFiles(entry);
                    if (count <= 0) count = listed;
                    if (add <= 0) add = listedAdd;
                    if (del <= 0) del = listedDel;
                }
                files += count;
                additions += add;
                deletions += del;
            }
            return (files, additions, deletions);
        }
    }

    private static (int Count, long Additions, long Deletions) SumFiles(JsonElement entry)
    {
        if (!entry.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) return (0, 0, 0);
        var count = 0;
        long additions = 0;
        long deletions = 0;
        foreach (var file in files.EnumerateArray())
        {
            if (file.ValueKind != JsonValueKind.Object) continue;
            count++;
            additions += Num(file, "additions");
            deletions += Num(file, "deletions");
        }
        return (count, additions, deletions);
    }

    /// <summary>Drops the oldest entry until there is room for one more. Called under <see cref="Gate"/>.</summary>
    private static void Evict()
    {
        while (FileCache.Count >= MaxCachedFiles && Order.TryDequeue(out var old))
        {
            // an entry re-read since it was queued carries a newer stamp, and its own queue slot is still behind this
            // one: dropping it here would lose a fresh parse, so only the stale stamp is removed
            if (FileCache.TryGetValue(old.Path, out var hit) && hit.Ticks == old.Ticks) FileCache.Remove(old.Path);
        }
    }

    /// <summary>Rebuilds <see cref="Order"/> from the live entries, newest last, so it cannot grow past what the
    /// cache holds. Called under <see cref="Gate"/> when it has drifted.</summary>
    private static void Prune()
    {
        var live = Order.Where(o => FileCache.TryGetValue(o.Path, out var hit) && hit.Ticks == o.Ticks).ToList();
        Order.Clear();
        foreach (var slot in live) Order.Enqueue(slot);
    }

    /// <summary>
    /// What the folder holds, as a stamp. WorkBuddy adding a file changes the list, which is the common case and
    /// costs one directory walk. Rewriting a file in place does not change the list — that is a chat doing more work
    /// in an existing record — so the stamp alone cannot be trusted and <see cref="Rescan"/> caps how long an answer
    /// stands. The list, not the folder's LastWriteTimeUtc, is the stamp because a filesystem's directory timestamp
    /// has coarse granularity (and on Windows a nonexistent path reports 1601-01-01 instead of failing), so it cannot
    /// be relied on to move when a file lands inside it.
    /// </summary>
    private static string Moved(string dir)
    {
        // a missing edition folder (e.g. ~/.workbuddy-ai on a CN-only machine) is an empty stamp: no files, no change
        if (!Directory.Exists(dir)) return "";
        try
        {
            var files = Directory.GetFiles(dir, "*.json");
            Array.Sort(files, StringComparer.Ordinal);
            return string.Join(",", files.Select(Path.GetFileName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}
