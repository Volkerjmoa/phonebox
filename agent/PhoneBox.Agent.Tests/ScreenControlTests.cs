using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>The Camera widget as this computer's mouse and keyboard, behind its own switch.</summary>
[Collection("Mouse sink")] // KeySender.TestMouseSink and DisplayLayout.Fake are static, like in TrackpadTests
public sealed class ScreenControlTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"phonebox-screenctl-{Guid.NewGuid():N}.json");
    private readonly List<KeySender.MouseCall> _calls = [];
    private readonly List<string> _typed = [];
    private readonly List<string> _keys = [];

    // a 2560x1440 main display with a 1920x1080 one to its left
    private static readonly DisplayRect Main = new(0, 0, 2560, 1440), Left = new(-1920, 360, 1920, 1080);

    public ScreenControlTests()
    {
        KeySender.TestMouseSink = call => _calls.Add(call);
        DisplayLayout.Fake = () => [Main, Left];
    }

    public void Dispose()
    {
        KeySender.TestMouseSink = null;
        DisplayLayout.Fake = null;
        File.Delete(_path);
        File.Delete(_path + ".bak");
    }

    private ConfigStore Store(bool control = true, bool desktop = true, string camera = "screen0001")
    {
        File.WriteAllText(_path, $$$"""
            {"cameras":{"desktop":{{{(desktop ? "true" : "false")}}},"desktopOverWifi":true,
              "sources":[{"id":"screen0001","kind":"desktop","name":""},{"id":"cam000001","name":"Door","url":"rtsp://10.0.0.3/a"}]},
             "pages":[{"id":"p","title":"P","widgets":[
               {"id":"s","type":"camera","x":0,"y":0,"w":4,"h":3,"options":{"camera":"{{{camera}}}","control":{{{(control ? "true" : "false")}}}}},
               {"id":"d","type":"dictate","x":4,"y":0,"w":4,"h":3,"options":{"control":true}}]}]}
            """);
        return new ConfigStore(_path);
    }

    private Dictation Typing(ConfigStore store) => new(store, NullLogger<Dictation>.Instance)
    {
        TypeText = (text, _) => { _typed.Add(text); return true; },
        SendCombo = combo => { _keys.Add(string.Join("+", combo)); return true; },
        Focused = () => new FocusedApp("notepad", false),
        CheckElevation = false,
    };

    [Fact]
    public void DisplaysAreTheMainOneFirstThenLeftToRight()
    {
        Assert.Equal([Main, Left], DisplayLayout.Order([(Left, false), (Main, true)]));
        Assert.Equal(Main, DisplayLayout.Area(1));
        Assert.Equal(Left, DisplayLayout.Area(2));
        Assert.Null(DisplayLayout.Area(3));
        // 0 is the whole desktop, the bounding box of every display
        Assert.Equal(new DisplayRect(-1920, 0, 4480, 1440), DisplayLayout.Area(0));
    }

    [Fact]
    public void XrandrMonitorsAreRead()
    {
        var found = DisplayLayout.ParseXrandr("""
            Monitors: 2
             0: +HDMI-1 1920/527x1080/296+2560+0  HDMI-1
             1: +*DP-1 2560/597x1440/336+0+0  DP-1
            """);
        Assert.Equal([new DisplayRect(0, 0, 2560, 1440), new DisplayRect(2560, 0, 1920, 1080)], found);
        Assert.Empty(DisplayLayout.ParseXrandr("Monitors: 0\n"));
    }

    [Fact]
    public void ATouchPointsAtThatSpotOfTheDisplayShown()
    {
        TrackpadHandler.Execute(new TrackpadPayload("moveto", null, 0.5, 0.25, 1));
        TrackpadHandler.Execute(new TrackpadPayload("moveto", null, 0, 1, 2));
        TrackpadHandler.Execute(new TrackpadPayload("moveto", null, 1, 1, 0));
        Assert.Equal([new("moveto", 1280, 360, 0), new("moveto", -1920, 1439, 0), new("moveto", 2559, 1439, 0)], _calls);
    }

    [Fact]
    public void APointOutsideThePictureStaysOnItsEdge()
    {
        TrackpadHandler.Execute(new TrackpadPayload("moveto", null, -3, 7, 1));
        Assert.Equal([new KeySender.MouseCall("moveto", 0, 1439, 0)], _calls);
    }

    [Fact]
    public void NoMoveForADisplayThatIsGoneOrANumberThatIsNot()
    {
        TrackpadHandler.Execute(new TrackpadPayload("moveto", null, 0.5, 0.5, 3));
        TrackpadHandler.Execute(new TrackpadPayload("moveto", null, double.NaN, 0.5, 1));
        TrackpadHandler.Execute(new TrackpadPayload("moveto", null, 0.5, null, 1));
        DisplayLayout.Fake = () => [];
        TrackpadHandler.Execute(new TrackpadPayload("moveto", null, 0.5, 0.5, 0));
        Assert.Empty(_calls);
    }

    [Fact]
    public void OnlyACameraOnTheDesktopWithItsSwitchControlsTheComputer()
    {
        Assert.True(TrackpadHandler.IsAllowed(Store().Get()));
        Assert.False(TrackpadHandler.IsAllowed(Store(control: false).Get()));
        // the screen switch off: nothing on show, nothing to control
        Assert.False(TrackpadHandler.IsAllowed(Store(desktop: false).Get()));
        // an IP camera is not this computer
        Assert.False(TrackpadHandler.IsAllowed(Store(camera: "cam000001").Get()));
    }

    [Fact]
    public void EachDisplayIsAFeedOfItsOwnCapturingOnlyThatDisplay()
    {
        var areas = new List<DisplayRect?>();
        using var feeds = new CameraFeeds(Store(), NullLogger<CameraFeeds>.Instance, (_, _, area, _) =>
        {
            areas.Add(area);
            return new Run();
        }, () => 1_000_000, () => "ffmpeg", timer: false, desktopSupported: true);
        Assert.Equal("starting", feeds.Frame(null, "p/s", display: 2).State);
        Assert.Equal("starting", feeds.Frame(null, "p/s", display: 0).State);
        Assert.Equal("starting", feeds.Frame(null, "p/s", display: 2).State);
        // an unplugged display shows the whole desktop: the feed that already runs for it
        Assert.Equal("starting", feeds.Frame(null, "p/s", display: 9).State);
        Assert.Equal([Left, null], areas);
    }

    [Fact]
    public void AFeedStartsOverWhenItsDisplayMoves()
    {
        var runs = new List<Run>();
        using var feeds = new CameraFeeds(Store(), NullLogger<CameraFeeds>.Instance, (_, _, _, _) =>
        {
            var r = new Run();
            runs.Add(r);
            return r;
        }, () => 1_000_000, () => "ffmpeg", timer: false, desktopSupported: true);
        feeds.Frame(null, "p/s", display: 2);
        DisplayLayout.Fake = () => [Main, Left with { X = 2560, Y = 0 }];
        feeds.Frame(null, "p/s", display: 2);
        Assert.Equal(2, runs.Count);
        Assert.True(runs[0].Disposed);
    }

    [Fact]
    public void FfmpegCapturesOnlyTheDisplayAsked()
    {
        var args = CameraFeeds.Arguments(new CameraSource { Kind = CameraFeeds.DesktopKind, Fps = 5 }, Left);
        var input = Array.IndexOf(args, "-i");
        Assert.Equal(["-offset_x", "-1920", "-offset_y", "360", "-video_size", "1920x1080", "-i", "desktop"], args[(input - 6)..(input + 2)]);
        // an RTSP camera never gets a region
        Assert.DoesNotContain("-offset_x", CameraFeeds.Arguments(new CameraSource { Url = "rtsp://10.0.0.3/a" }, Left));
    }

    [Fact]
    public async Task TheScreensKeyboardTypesTheTextAsItIs()
    {
        var typing = Typing(Store());
        Assert.Equal((200, (string?)null), await typing.TypeAsync(null, "p/s", "a  b", default));
        Assert.Equal((200, (string?)null), await typing.TypeAsync(null, "p/s", " ", default));
        // no trailing space and no collapsed spaces, unlike a dictation; control characters still never get through
        Assert.Equal(["a  b", " "], _typed);
        Assert.Equal((400, "nothing to type"), await typing.TypeAsync(null, "p/s", "\n", default));
    }

    [Fact]
    public async Task TheScreensKeyboardHasTheComputersKeys()
    {
        var typing = Typing(Store());
        foreach (var (key, mods) in new[] { ("c", "ctrl"), ("win", ""), ("delete", ""), ("f5", ""), ("r", "win"), ("7", "") })
            Assert.Equal((200, (string?)null), await typing.PressAsync(null, "p/s", key, mods, default));
        Assert.Equal(["ctrl+c", "win", "delete", "f5", "win+r", "7"], _keys);
        Assert.Equal(400, (await typing.PressAsync(null, "p/s", "f13", null, default)).Status);
        Assert.Equal(400, (await typing.PressAsync(null, "p/s", "ctrl", "ctrl", default)).Status);
        // the dictation widget keeps its own short list
        Assert.Equal(400, (await typing.PressAsync(null, "p/d", "c", "ctrl", default)).Status);
        Assert.Equal(400, (await typing.PressAsync(null, "p/d", "win", null, default)).Status);
    }

    [Fact]
    public async Task NoTypingWithoutTheCamerasSwitchOrTheScreen()
    {
        Assert.Equal(403, (await Typing(Store(control: false)).TypeAsync(null, "p/s", "x", default)).Status);
        Assert.Equal(403, (await Typing(Store(desktop: false)).PressAsync(null, "p/s", "enter", null, default)).Status);
        Assert.Equal(403, (await Typing(Store(camera: "cam000001")).TypeAsync(null, "p/s", "x", default)).Status);
        Assert.Empty(_typed);
        Assert.Empty(_keys);
    }

    [Fact]
    public async Task TheClipboardGoesBothWaysForTheScreenOnly()
    {
        var clipboard = "from the computer";
        var typing = Typing(Store());
        typing.ReadClipboard = () => clipboard;
        typing.WriteClipboard = text => clipboard = text;
        Assert.Equal((200, "from the computer", (string?)null), typing.CopyFromComputer(null, "p/s"));
        Assert.Equal((200, (string?)null), await typing.PasteAsync(null, "p/s", "from the phone\nline two", default));
        // put on the clipboard as it is, line breaks and all, then pasted with the platform's shortcut
        Assert.Equal("from the phone\nline two", clipboard);
        Assert.Equal([OperatingSystem.IsMacOS() ? "win+v" : "ctrl+v"], _keys);
        Assert.Equal(400, (await typing.PasteAsync(null, "p/s", "", default)).Status);
        Assert.Equal(413, (await typing.PasteAsync(null, "p/s", new string('x', Dictation.MaxClipboard + 1), default)).Status);
    }

    [Fact]
    public async Task NoClipboardForTheDictationWidgetOrWithoutControl()
    {
        foreach (var (typing, widget) in new[] { (Typing(Store()), "p/d"), (Typing(Store(control: false)), "p/s"), (Typing(Store(camera: "cam000001")), "p/s") })
        {
            typing.ReadClipboard = () => throw new InvalidOperationException("read");
            typing.WriteClipboard = _ => throw new InvalidOperationException("written");
            Assert.Equal(403, typing.CopyFromComputer(null, widget).Status);
            Assert.Equal(403, (await typing.PasteAsync(null, widget, "x", default)).Status);
        }
        Assert.Empty(_keys);
    }

    [Fact]
    public void AVideoLevelSetsTheSizeTheRateAndTheFrameRate()
    {
        string[] mf = ["-c:v", "h264_mf", "-hw_encoding", "1", "-scenario", "display_remoting", "-b:v", "8M", "-g", "60"];
        var top = ScreenVideo.Arguments(null, 0, mf, 0);
        Assert.Contains("scale='min(1920,iw)':-2", string.Join(' ', top));
        Assert.Equal("8000k", top[Array.IndexOf(top, "-b:v") + 1]);
        var last = ScreenVideo.Arguments(null, 0, mf, ScreenVideo.Levels.Length - 1);
        var joined = string.Join(' ', last);
        Assert.Contains("scale='min(960,iw)':-2", joined);
        Assert.Contains("framerate=20", joined);
        Assert.Equal("1000k", last[Array.IndexOf(last, "-b:v") + 1]);
        Assert.Equal("1000k", last[Array.IndexOf(last, "-maxrate") + 1]);
        Assert.Equal("40", last[Array.IndexOf(last, "-g") + 1]);
        // x264 keeps its quality mode, held under the level's rate
        string[] x264 = ["-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-crf", "26", "-g", "60"];
        var capped = ScreenVideo.ForLevel(x264, 2);
        Assert.DoesNotContain("-b:v", capped);
        Assert.Equal("2000k", capped[Array.IndexOf(capped, "-maxrate") + 1]);
        Assert.Equal("1000k", capped[Array.IndexOf(capped, "-bufsize") + 1]);
        // a level out of range is the nearest one
        Assert.Equal<string>(ScreenVideo.ForLevel(mf, 0), ScreenVideo.ForLevel(mf, -3));
        Assert.Equal("8M", mf[7]); // not changed in place
    }

    private sealed class Run : ICameraRun
    {
        public bool HasEnded => false;
        public string? LastError => null;
        public bool Disposed;
        public void Dispose() => Disposed = true;
    }
}
