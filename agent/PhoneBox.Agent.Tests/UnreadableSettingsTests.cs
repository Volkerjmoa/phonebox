using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

/// <summary>
/// A settings file that can't be read (a hand edit with a value of the wrong type) is never written over: the agent runs on
/// older settings or the defaults then, and saving those would lose everything the file holds.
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
        Assert.False(File.Exists(FilePath + ".bak"));
        Assert.Empty(store.Get().TrustedUsbSerials ?? []);
    }

    [Fact]
    public void ASaveIsRefusedAndNamesThePlaceButNotTheValue()
    {
        File.WriteAllText(FilePath, Broken);
        var store = new ConfigStore(FilePath);
        foreach (var version in new long?[] { store.Version, null })
        {
            var error = store.Save("""{"weather":{"city":"Tallinn"}}""", version);
            Assert.Contains("$.lan.extraHosts, line 1", error);
            Assert.DoesNotContain("192.168.1.5", error);
        }
        Assert.Equal(Broken, File.ReadAllText(FilePath));
    }

    [Fact]
    public void ARunningAgentKeepsTheHandEditTooAndSavesAgainOnceItIsCorrected()
    {
        var store = new ConfigStore(FilePath);
        Assert.Null(store.Save("""{"weather":{"city":"Izmir"}}""")); // no file yet: nothing to lose
        File.WriteAllText(FilePath, Broken);
        File.SetLastWriteTimeUtc(FilePath, DateTime.UtcNow.AddSeconds(5));
        Assert.NotNull(store.Save("""{"weather":{"city":"Tallinn"}}"""));
        Assert.Equal(Broken, File.ReadAllText(FilePath));
        Assert.Equal("Izmir", store.Get().Weather.City); // what was read last stays in use

        File.WriteAllText(FilePath, Broken.Replace("\"192.168.1.5\"", "[\"192.168.1.5\"]"));
        File.SetLastWriteTimeUtc(FilePath, DateTime.UtcNow.AddSeconds(10));
        Assert.Null(store.Save("""{"weather":{"city":"Tallinn"}}"""));
        Assert.Equal("Tallinn", store.Get().Weather.City);
    }
}
