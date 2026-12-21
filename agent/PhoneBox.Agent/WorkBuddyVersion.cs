using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// What WorkBuddy looks like on this computer, read from its own files and cached by their
/// stamps. The probe answers "what is installed and which file shapes are in use" for the
/// version-compatibility layer (and for anything that must know before it writes). It reads
/// three launch markers and one schema version per known file family, keeps nothing but the
/// fingerprint (never file contents), and never writes: the installed WorkBuddy is a
/// read-only neighbour (see <see cref="WorkBuddyDb"/> for the same stance). Every failure is
/// a definite answer — a missing, unreadable or malformed marker reads as unknown — so a
/// probe that cannot see never blocks a caller that could have worked anyway.
/// </summary>
public static class WorkBuddyVersion
{
    /// <summary>One probe's answer: the installed app version, the schema version of each
    /// known file family, and how much of that the probe actually saw. A field left null was
    /// not readable this pass — the probe never guesses a value it did not read.</summary>
    public sealed record Snapshot(
        string? AppVersion,
        string? Build,
        string? StartupSeedVersion,
        IReadOnlyDictionary<string, int> Schemas,
        Quality ProbeQuality);

    /// <summary>How complete the pass was: <c>Full</c> (the launch marker answered),
    /// <c>Partial</c> (at least one marker did) or <c>Unknown</c> (nothing readable at all —
    /// most likely WorkBuddy is not installed in that home).</summary>
    public enum Quality { Unknown, Partial, Full }

    private static readonly object Gate = new();
    private static string _stamp = "";
    private static Snapshot _snapshot = None();

    private static Snapshot None() => new(null, null, null, EmptySchemas, Quality.Unknown);

    private static IReadOnlyDictionary<string, int> EmptySchemas { get; } =
        new Dictionary<string, int>(StringComparer.Ordinal).AsReadOnly();

    /// <summary>Every file family whose schema version the probe reads, with the id the
    /// compatibility layer registers that family under. The list is the probe's whole
    /// notion of "known files": a family added later lands here and nowhere else.</summary>
    internal static readonly (string Id, string FileName)[] Families =
    [
        ("workbuddy.display-names", "workspace-display-names.json"),
        ("workbuddy.changes-index", "changes-index"),
    ];

    /// <summary>The current snapshot, re-read only when a watched file moved. The stamp
    /// covers every file the probe reads, so a write to any one of them refreshes the
    /// whole answer; a read that failed is not a refresh, and the caller tries again later.</summary>
    public static Snapshot Probe(string? homeDir = null, WorkBuddyEdition? edition = null)
    {
        edition ??= WorkBuddyEdition.Cn;
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0) return None();
        var root = Path.Combine(home, edition.Folder);
        return ProbeRoot(root);
    }

    /// <summary>The snapshot for one edition root, cached until any watched file moves.</summary>
    internal static Snapshot ProbeRoot(string root)
    {
        var stamp = Stamp(root);
        lock (Gate)
        {
            if (stamp == _stamp) return _snapshot;
            var seen = false;
            var transient = false;

            var (app, build) = LaunchMarkers(Path.Combine(root, "last-launch.json"), ref seen, ref transient);
            var seed = LaunchMarker(Path.Combine(root, "startup-seed-version.json"), "appVersion", ref seen, ref transient);
            var schemas = SchemaVersions(root, ref seen, ref transient);
            var snapshot = new Snapshot(app, build, seed, schemas,
                seen ? Quality.Partial : Quality.Unknown);
            // The launch marker is the one file that is rewritten on every start, so when it
            // answered at all the probe has really seen this install, not a leftover of one.
            if (app is not null) snapshot = snapshot with { ProbeQuality = Quality.Full };

            // A transient IO failure (locked file, sharing violation) must not commit the
            // cache stamp: the caller retries on the next call. Definite answers (missing,
            // malformed) are cached so a missing WorkBuddy is not re-probed every time.
            if (!transient)
            {
                _stamp = stamp;
                _snapshot = snapshot;
            }
            return snapshot;
        }
    }

    /// <summary>The stamp every watched file contributes to: a change to any one of them
    /// invalidates the whole snapshot, because the answers belong together.</summary>
    private static string Stamp(string root)
    {
        var parts = new List<string> { root };
        parts.Add(FileStamp(Path.Combine(root, "last-launch.json")));
        parts.Add(FileStamp(Path.Combine(root, "startup-seed-version.json")));
        foreach (var (_, name) in Families)
        {
            var path = Path.Combine(root, name);
            parts.Add(Directory.Exists(path) ? DirectoryStamp(path) : FileStamp(path));
        }
        return string.Join("|", parts);
    }

    private static string FileStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.LastWriteTimeUtc.Ticks + "+" + info.Length : "-";
        }
        catch { return "?"; }   // an unlstatable file reads as moved: the next probe re-answers
    }

    /// <summary>The stamp of a directory family: the first JSON record's path, timestamp and
    /// length, or a sentinel for an empty directory so adding a record changes the stamp.</summary>
    private static string DirectoryStamp(string path)
    {
        try
        {
            foreach (var record in Directory.EnumerateFiles(path, "*.json").Take(1))
            {
                var info = new FileInfo(record);
                return record + "|" + info.LastWriteTimeUtc.Ticks + "+" + info.Length;
            }
            return "empty-dir";
        }
        catch { return "?"; }
    }

    /// <summary>Version and build from one read of last-launch.json: null when the file is
    /// missing, unreadable or shaped wrong — a probe never throws, and never guesses.</summary>
    private static (string? Version, string? Build) LaunchMarkers(string file, ref bool seen, ref bool transient)
    {
        try
        {
            var text = SharedFile.ReadAllText(file);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (null, null);
            string? ReadField(string field)
            {
                return doc.RootElement.TryGetProperty(field, out var v)
                    && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s
                    ? s : null;
            }
            var version = ReadField("version");
            var build = ReadField("build");
            if (version is not null || build is not null) seen = true;
            return (version, build);
        }
        // No WorkBuddy here, or no marker yet: a definite unknown, not an error.
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return (null, null); }
        catch (IOException) { transient = true; return (null, null); }
        catch (UnauthorizedAccessException) { transient = true; return (null, null); }
        catch { return (null, null); }   // locked, half-written or malformed: unknown this pass
    }

    /// <summary>One string field from a one-object JSON marker: null when the file is
    /// missing, unreadable or shaped wrong — a probe never throws, and never guesses.</summary>
    private static string? LaunchMarker(string file, string field, ref bool seen, ref bool transient)
    {
        try
        {
            using var doc = JsonDocument.Parse(SharedFile.ReadAllText(file));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(field, out var v)
                && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s)
            {
                seen = true;
                return s;
            }
            return null;
        }
        // No WorkBuddy here, or no marker yet: a definite unknown, not an error.
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (IOException) { transient = true; return null; }
        catch (UnauthorizedAccessException) { transient = true; return null; }
        catch { return null; }   // locked, half-written or malformed: unknown this pass, tried again later
    }

    /// <summary>The <c>version</c> field each known family carries (a directory family
    /// answers with the version of its first record). A family that answers at all marks
    /// the pass as having seen something.</summary>
    private static IReadOnlyDictionary<string, int> SchemaVersions(string root, ref bool seen, ref bool transient)
    {
        var schemas = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (id, name) in Families)
        {
            var version = FamilyVersion(Path.Combine(root, name), ref seen, ref transient);
            if (version is { } v) schemas[id] = v;
        }
        return schemas.AsReadOnly();
    }

    private static int? FamilyVersion(string path, ref bool seen, ref bool transient)
    {
        try
        {
            if (Directory.Exists(path))
            {
                foreach (var record in Directory.EnumerateFiles(path, "*.json").Take(1))
                    return SchemaVersion(record, ref seen, ref transient);
                return null;   // the family exists but has never written a record
            }
            return SchemaVersion(path, ref seen, ref transient);
        }
        catch (IOException) { transient = true; return null; }
        catch (UnauthorizedAccessException) { transient = true; return null; }
        catch { return null; }
    }

    private static int? SchemaVersion(string file, ref bool seen, ref bool transient)
    {
        try
        {
            using var doc = JsonDocument.Parse(SharedFile.ReadAllText(file));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("version", out var v)
                && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n))
            {
                seen = true;
                return n;
            }
            return null;
        }
        // No WorkBuddy here, or no marker yet: a definite unknown, not an error.
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (IOException) { transient = true; return null; }
        catch (UnauthorizedAccessException) { transient = true; return null; }
        catch { return null; }
    }
}
