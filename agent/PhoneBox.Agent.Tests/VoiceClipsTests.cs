using Microsoft.AspNetCore.Http;
using Xunit;

namespace PhoneBox.Agent.Tests;

public sealed class VoiceClipsTests : IDisposable
{
    private const string Id = "0123456789abcdef0123456789ABCDEF";
    private readonly string _dir = Directory.CreateTempSubdirectory("phonebox-voice-").FullName;
    private VoiceClips Clips => new(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData(".mp3", "audio/mpeg")]
    [InlineData(".ogg", "audio/ogg")]
    [InlineData(".wav", "audio/wav")]
    public void ReadsAClipByItsId(string extension, string contentType)
    {
        File.WriteAllBytes(Path.Combine(_dir, Id + extension), [1, 2, 3]);
        var clip = Clips.Read(Id);
        Assert.Equal([1, 2, 3], clip!.Value.Bytes);
        Assert.Equal(contentType, clip.Value.ContentType);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("say")]
    [InlineData("../0123456789abcdef0123456789abc")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef0")]
    [InlineData("0123456789abcdef0123456789abcdeg")]
    [InlineData("٠123456789abcdef0123456789abcdef")] // a digit, but not a hex one
    public void RefusesAnythingThatIsNotAnId(string? id)
    {
        Assert.False(VoiceClips.IsValidId(id));
        Assert.Null(Clips.Read(id));
    }

    [Fact]
    public void AMissingFolderOrAnotherFileTypeIsNoClip()
    {
        Assert.Null(new VoiceClips(Path.Combine(_dir, "missing")).Read(Id));
        File.WriteAllText(Path.Combine(_dir, Id + ".json"), "{}");
        Assert.Null(Clips.Read(Id));
    }

    [Fact]
    public void AnEmptyOrTooLargeClipIsNotServed()
    {
        var path = Path.Combine(_dir, Id + ".wav");
        File.WriteAllBytes(path, []);
        Assert.Null(Clips.Read(Id));
        using (var file = File.Create(path)) file.SetLength(VoiceClips.MaxBytes);
        Assert.Equal(VoiceClips.MaxBytes, Clips.Read(Id)!.Value.Bytes.Length);
        using (var file = File.OpenWrite(path)) file.SetLength(VoiceClips.MaxBytes + 1L);
        Assert.Null(Clips.Read(Id));
    }

    [Fact]
    public void ThePhoneMayReadAClipAndAWebhookSenderMayNot()
    {
        var path = new PathString("/api/voice/" + Id);
        Assert.True(Lan.AllowedOverLan(path));
        Assert.False(Lan.IsWebhook(path));
    }
}
