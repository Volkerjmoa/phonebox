using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

/// <summary>
/// A settings file that can't be read (a hand edit with a value of the wrong type) is never lost: the agent runs on
/// older settings or the defaults then, so it writes nothing on its own, and a save keeps a copy of the file first.
/// </summary>
public sealed class UnreadableSettingsTests : IDisposable
{
    private const string Broken = """{"weather":{"city":"Izmir"},"ignoredDeviceSerials":["R58BAD"],"lan":{"extraHosts":"192.168.1.5"}}""";
    private readonly string _dir = Directory.CreateTempSubdirectory("phonebox-unreadable-").FullName;
    private string FilePath => Path.Combine(_dir, "config.json");

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void AStartLeavesTheFileAsItIsAndTrustsNoPhone()
    {
        File.WriteAllText(FilePath, Broken);
        var store = new ConfigStore(FilePath);
        store.PersistGenerated();
        Assert.False(UsbTrust.Migrate(store, fileExistedBefore: true, ranBefore: true, ["R58BAD", "R58NEW"], _ => false, NullLogger.Instance));
        Assert.Equal(Broken, File.ReadAllText(FilePath));
        Assert.Equal([FilePath], Directory.GetFiles(_dir)); // no .bak either: nothing was written
        Assert.Empty(store.Get().TrustedUsbSerials ?? []);
    }

    [Fact]
    public void ASaveKeepsACopyThatTheNextSaveLeavesAlone()
    {
        File.WriteAllText(FilePath, Broken);
        var store = new ConfigStore(FilePath);
        Assert.Null(store.Save("""{"weather":{"city":"Tallinn"}}""", store.Version));
        Assert.Null(store.Save("""{"weather":{"city":"Riga"}}""", store.Version)); // config.json.bak is the first save's now
        Assert.Equal("Riga", store.Get().Weather.City);
        Assert.Equal(Broken, File.ReadAllText(store.UnreadableCopy));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.UnreadableCopy)); // it holds keys
    }

    [Fact]
    public void ASaveThatCannotKeepACopyWritesNothing()
    {
        File.WriteAllText(FilePath, Broken);
        var store = new ConfigStore(FilePath);
        Directory.CreateDirectory(store.UnreadableCopy); // in the way of the copy
        Assert.Contains("nothing was saved", store.Save("""{"weather":{"city":"Tallinn"}}"""));
        Assert.Equal(Broken, File.ReadAllText(FilePath));
    }

    [Fact]
    public void AHandEditUnderARunningAgentIsKeptTooAndAReadableFileNeedsNoCopy()
    {
        var store = new ConfigStore(FilePath);
        Assert.Null(store.Save("""{"weather":{"city":"Izmir"}}""")); // no file yet: nothing to lose
        Assert.Null(store.Save("""{"weather":{"city":"Riga"}}"""));
        Assert.False(File.Exists(store.UnreadableCopy));
        File.WriteAllText(FilePath, Broken);
        File.SetLastWriteTimeUtc(FilePath, DateTime.UtcNow.AddSeconds(5));
        Assert.Equal("Riga", store.Get().Weather.City); // what was read last stays in use
        Assert.Null(store.Save("""{"weather":{"city":"Tallinn"}}"""));
        Assert.Equal(Broken, File.ReadAllText(store.UnreadableCopy));
    }
}
