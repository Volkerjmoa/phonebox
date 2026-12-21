using PhoneBox.Agent;
using Xunit;

/// <summary>
/// The version probe: what it reads from an installed WorkBuddy's markers, what a
/// missing, malformed or half-written marker reads as (unknown, never a throw), when
/// the stamp refreshes the answer, and that it writes nothing of its own.
/// </summary>
public sealed class WorkBuddyVersionTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("pb-wb-version-").FullName;

    private string Root => Path.Combine(_home, ".workbuddy");

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void No_home_reads_unknown_and_does_not_throw()
    {
        var snapshot = WorkBuddyVersion.Probe(_home);
        Assert.Null(snapshot.AppVersion);
        Assert.Null(snapshot.Build);
        Assert.Null(snapshot.StartupSeedVersion);
        Assert.Equal(WorkBuddyVersion.Quality.Unknown, snapshot.ProbeQuality);
        Assert.Empty(snapshot.Schemas);
    }

    [Fact]
    public void Launch_marker_answers_app_version_and_build()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "last-launch.json"),
            """{"version":"5.13.2","build":"396a5079","timestamp":"2026-12-20T11:09:23.074Z"}""");
        var snapshot = WorkBuddyVersion.Probe(_home);
        Assert.Equal("5.13.2", snapshot.AppVersion);
        Assert.Equal("396a5079", snapshot.Build);
        Assert.Equal(WorkBuddyVersion.Quality.Full, snapshot.ProbeQuality);
    }

    [Fact]
    public void Startup_seed_answers_its_own_field()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "startup-seed-version.json"), """{"appVersion":"5.12.0"}""");
        var snapshot = WorkBuddyVersion.Probe(_home);
        Assert.Equal("5.12.0", snapshot.StartupSeedVersion);
        Assert.Equal(WorkBuddyVersion.Quality.Partial, snapshot.ProbeQuality);
    }

    [Fact]
    public void A_mismatched_pair_of_markers_is_reported_not_reconciled()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "last-launch.json"), """{"build":"396a5079"}""");
        File.WriteAllText(Path.Combine(Root, "startup-seed-version.json"), """{"appVersion":"5.12.0"}""");
        var snapshot = WorkBuddyVersion.Probe(_home);
        // The probe reports what it saw; judging the mismatch is the compatibility layer's job.
        // (The version field stays null, so the pass is Partial: only the launch marker's
        //  build answered, and Full means the marker carried a version.)
        Assert.Null(snapshot.AppVersion);
        Assert.Equal("5.12.0", snapshot.StartupSeedVersion);
        Assert.Equal(WorkBuddyVersion.Quality.Partial, snapshot.ProbeQuality);
    }

    [Fact]
    public void A_schema_version_of_a_known_file_family_is_read()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "workspace-display-names.json"),
            """{"version": 1, "workspaces": {}}""");
        var snapshot = WorkBuddyVersion.Probe(_home);
        Assert.True(snapshot.Schemas.TryGetValue("workbuddy.display-names", out var v));
        Assert.Equal(1, v);
        Assert.Equal(WorkBuddyVersion.Quality.Partial, snapshot.ProbeQuality);
    }

    [Fact]
    public void A_directory_family_answers_with_its_first_record()
    {
        Directory.CreateDirectory(Path.Combine(Root, "changes-index"));
        File.WriteAllText(Path.Combine(Root, "changes-index", "chat-1.json"), """{"version": 2, "changes": []}""");
        var snapshot = WorkBuddyVersion.Probe(_home);
        Assert.True(snapshot.Schemas.TryGetValue("workbuddy.changes-index", out var v));
        Assert.Equal(2, v);
    }

    [Fact]
    public void An_empty_directory_family_leaves_the_schema_out()
    {
        Directory.CreateDirectory(Path.Combine(Root, "changes-index"));
        var snapshot = WorkBuddyVersion.Probe(_home);
        Assert.False(snapshot.Schemas.ContainsKey("workbuddy.changes-index"));
    }

    [Fact]
    public void A_malformed_marker_reads_unknown_not_a_crash()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "last-launch.json"), "{ not json");
        var snapshot = WorkBuddyVersion.Probe(_home);
        Assert.Null(snapshot.AppVersion);
        Assert.Equal(WorkBuddyVersion.Quality.Unknown, snapshot.ProbeQuality);
    }

    [Fact]
    public void A_marker_with_the_wrong_field_shape_reads_null()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "last-launch.json"), """{"version": 5}""");
        var snapshot = WorkBuddyVersion.Probe(_home);
        Assert.Null(snapshot.AppVersion);   // a number where the string belongs is not a version
    }

    [Fact]
    public void The_snapshot_is_cached_until_a_watched_file_moves()
    {
        Directory.CreateDirectory(Root);
        var file = Path.Combine(Root, "last-launch.json");
        File.WriteAllText(file, """{"version":"5.13.2"}""");
        var first = WorkBuddyVersion.Probe(_home);
        Assert.Equal("5.13.2", first.AppVersion);
        // No change: the cached answer comes back.
        Assert.Equal("5.13.2", WorkBuddyVersion.Probe(_home).AppVersion);
        File.WriteAllText(file, """{"version":"5.14.0"}""");
        // Windows timestamps are coarse: force a distinct last-write time so the stamp
        // differs even when the filesystem would report the same tick for both writes.
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(2));
        Assert.Equal("5.14.0", WorkBuddyVersion.Probe(_home).AppVersion);
    }

    [Fact]
    public void The_two_editions_are_probed_independently()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "last-launch.json"), """{"version":"5.13.2"}""");
        var globalHome = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy-ai")).Parent!.FullName;
        var global = WorkBuddyVersion.Probe(globalHome, WorkBuddyEdition.Global);
        Assert.Null(global.AppVersion);   // the other edition's home has no marker of its own
        Assert.Equal("5.13.2", WorkBuddyVersion.Probe(_home).AppVersion);
    }

    [Fact]
    public void A_transient_io_failure_does_not_cache_the_snapshot()
    {
        Directory.CreateDirectory(Root);
        var file = Path.Combine(Root, "last-launch.json");
        File.WriteAllText(file, """{"version":"5.13.2"}""");
        var first = WorkBuddyVersion.Probe(_home);
        Assert.Equal("5.13.2", first.AppVersion);

        // Write new content (changes the stamp), then lock the file so the read fails.
        // The stamp change forces the probe into the read path, where the lock causes
        // a transient IOException that must NOT commit the cache.
        File.WriteAllText(file, """{"version":"5.14.0"}""");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(2));
        using var lockStream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var locked = WorkBuddyVersion.Probe(_home);
        Assert.Null(locked.AppVersion);   // the transient read returned nothing
        lockStream.Dispose();

        // Without caching the transient failure, the old stamp is kept, so the next
        // probe sees stamp != _stamp and re-reads the file.
        Assert.Equal("5.14.0", WorkBuddyVersion.Probe(_home).AppVersion);
    }

    [Fact]
    public void A_directory_family_stamp_detects_new_records()
    {
        var dir = Path.Combine(Root, "changes-index");
        Directory.CreateDirectory(dir);
        var first = WorkBuddyVersion.Probe(_home);
        Assert.False(first.Schemas.ContainsKey("workbuddy.changes-index"));

        // Adding a record changes the directory stamp even when the directory's own
        // metadata has not changed.
        File.WriteAllText(Path.Combine(dir, "chat-1.json"), """{"version": 2, "changes": []}""");
        var second = WorkBuddyVersion.Probe(_home);
        Assert.True(second.Schemas.TryGetValue("workbuddy.changes-index", out var v));
        Assert.Equal(2, v);
    }

    [Fact]
    public void The_schema_dictionary_is_truly_immutable()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "last-launch.json"), """{"version":"5.13.2"}""");
        var snapshot = WorkBuddyVersion.Probe(_home);
        // A cast to the mutable Dictionary type must throw, not silently mutate.
        Assert.Throws<NotSupportedException>(() =>
        {
            var dict = (IDictionary<string, int>)snapshot.Schemas;
            dict.Add("x", 1);
        });
    }

    [Fact]
    public void An_empty_home_dir_returns_unknown()
    {
        // An empty home path (not null — that would use the real user profile) returns
        // the None sentinel without touching the filesystem.
        var snapshot = WorkBuddyVersion.Probe("");
        Assert.Null(snapshot.AppVersion);
        Assert.Null(snapshot.Build);
        Assert.Null(snapshot.StartupSeedVersion);
        Assert.Equal(WorkBuddyVersion.Quality.Unknown, snapshot.ProbeQuality);
        Assert.Empty(snapshot.Schemas);
    }

    [Fact]
    public void A_non_object_launch_marker_returns_nothing()
    {
        Directory.CreateDirectory(Root);
        // A JSON array is valid JSON but not the expected object shape.
        File.WriteAllText(Path.Combine(Root, "last-launch.json"), """["version","5.13.2"]""");
        var snapshot = WorkBuddyVersion.Probe(_home);
        Assert.Null(snapshot.AppVersion);
        Assert.Null(snapshot.Build);
        Assert.Equal(WorkBuddyVersion.Quality.Unknown, snapshot.ProbeQuality);
    }

    [Fact]
    public void A_schema_file_without_a_version_field_returns_null()
    {
        Directory.CreateDirectory(Root);
        // A valid JSON object that simply lacks the "version" property.
        File.WriteAllText(Path.Combine(Root, "workspace-display-names.json"),
            """{"workspaces": {"default": "My PC"}}""");
        var snapshot = WorkBuddyVersion.Probe(_home);
        Assert.False(snapshot.Schemas.ContainsKey("workbuddy.display-names"));
    }

    [Fact]
    public void A_malformed_startup_seed_does_not_crash()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "startup-seed-version.json"), "{ broken");
        var snapshot = WorkBuddyVersion.Probe(_home);
        Assert.Null(snapshot.StartupSeedVersion);
    }

    [Fact]
    public void The_probe_writes_nothing()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "last-launch.json"), """{"version":"5.13.2"}""");
        var before = Directory.GetFileSystemEntries(Root, "*", SearchOption.AllDirectories);
        WorkBuddyVersion.Probe(_home);
        WorkBuddyVersion.Probe(_home);
        var after = Directory.GetFileSystemEntries(Root, "*", SearchOption.AllDirectories);
        Assert.Equal(before, after);   // same entries, same count: a read-only neighbour
    }
}
