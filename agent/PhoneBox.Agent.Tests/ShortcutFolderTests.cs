using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

/// <summary>Shortcut folders: a key that holds other keys and opens them in a window on the phone (#2319).</summary>
public sealed class ShortcutFolderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("phonebox-folder-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private AgentConfig Load(string json)
    {
        var path = Path.Combine(_dir, $"config-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return new ConfigStore(path).Get();
    }

    private static JsonElement PublicKey(AgentConfig c, int i) =>
        JsonDocument.Parse(JsonSerializer.Serialize(c.ToPublic(), ConfigStore.WriteOpts)).RootElement.GetProperty("shortcuts")[i].Clone();

    [Fact]
    public void AFolderKeepsKeysThatExistOnceEachAndNoFolder()
    {
        var c = Load("""
            {"shortcuts":[{"id":"work","label":"Work","folder":[" a ","gone","a","work","other",null,"b"],"folderKeepOpen":true},
                          {"id":"other","label":"Other","folder":["b"]},
                          {"id":"a","label":"A","cmd":"a.exe"},{"id":"b","label":"B","cmd":"b.exe"}]}
            """);
        Assert.Equal(["a", "b"], c.Shortcuts[0].Folder);
        Assert.True(c.Shortcuts[0].FolderKeepOpen);
        Assert.Equal(["b"], c.Shortcuts[1].Folder);
        Assert.Equal(["a", "b"], PublicKey(c, 0).GetProperty("folder").EnumerateArray().Select(x => x.GetString()));
        Assert.True(PublicKey(c, 0).GetProperty("folderKeepOpen").GetBoolean());
    }

    [Fact]
    public void AFolderDoesNothingElse()
    {
        var c = Load("""
            {"pages":[{"id":"home","title":"Home","widgets":[]},{"id":"chat","title":"Chat","subPage":true,"widgets":[]}],
             "shortcuts":[{"id":"f","label":"F","cmd":"f.exe","args":"x","toggle":true,"stateKey":"k","longPress":"a","subPage":"chat","subPageHold":true,"folder":["a"]},
                          {"id":"a","label":"A","cmd":"a.exe","longPress":"f"},
                          {"id":"c","label":"C","cmd":"builtin:cycle","cycle":["f","a"]}]}
            """);
        var f = c.Shortcuts[0];
        Assert.Equal("", f.Cmd);
        Assert.Null(f.Args);
        Assert.False(f.Toggle);
        Assert.Null(f.StateKey);
        Assert.Null(f.LongPress);
        Assert.Null(f.SubPage);
        Assert.False(f.SubPageHold);
        Assert.Null(c.Shortcuts[1].LongPress);      // holding a key can't run a folder
        Assert.Equal(["a"], c.Shortcuts[2].Cycle);  // nor can a cycle
        Assert.Null(Shortcuts.Run(c, "f", NullLogger.Instance));
    }

    [Fact]
    public void AnOrdinaryKeyHasNoFolder()
    {
        var c = Load("""{"shortcuts":[{"id":"a","label":"A","cmd":"a.exe","folderKeepOpen":true}]}""");
        Assert.Null(c.Shortcuts[0].Folder);
        Assert.False(c.Shortcuts[0].FolderKeepOpen);
        Assert.False(PublicKey(c, 0).TryGetProperty("folder", out var folder) && folder.ValueKind != JsonValueKind.Null);
    }

    [Theory]
    [InlineData("[\"b\"]", 1)]
    [InlineData("[]", 0)]        // an empty folder is still a folder: the phone says so
    [InlineData("[\"gone\"]", 0)] // its last key was deleted
    public void AFolderIsSavedWithoutACommand(string folder, int keys)
    {
        var store = new ConfigStore(Path.Combine(_dir, "save.json"));
        Assert.Null(store.Save($$"""{"shortcuts":[{"id":"f","label":"F","cmd":"","folder":{{folder}}},{"id":"b","label":"B","cmd":"b.exe"}]}"""));
        Assert.Equal(keys, store.Get().Shortcuts[0].Folder?.Count);
    }
}
