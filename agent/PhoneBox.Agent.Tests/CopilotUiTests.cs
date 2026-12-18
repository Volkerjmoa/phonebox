using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

public class CopilotUiTests
{
    private static string Resource(string name)
    {
        using var stream = typeof(AgentConfig).Assembly.GetManifestResourceStream(name);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void WidgetsOfferCopilotInAllQuotaProviderLists()
    {
        using var doc = JsonDocument.Parse(Resource("widgets.json"));
        foreach (var type in new[] { "quotas", "codexbar", "quotaring", "clock" })
        {
            var widget = doc.RootElement.EnumerateArray().Single(w => w.GetProperty("type").GetString() == type);
            var key = type == "quotaring" ? "provider" : "providers";
            var option = widget.GetProperty("options").EnumerateArray().Single(o => o.GetProperty("key").GetString() == key);
            Assert.Contains(option.GetProperty("choices").EnumerateArray(), choice =>
                choice[0].GetString() == "copilot" && choice[1].GetString() == "Copilot");
        }
    }

    [Fact]
    public void SettingsBindsBothCopilotSwitches()
    {
        var html = Resource("settings.html");
        Assert.Contains("data-bind=\"copilot.watchWsl\"", html);
        Assert.Contains("data-bind=\"copilot.shareSessionTitles\"", html);
        Assert.Contains("../panel/locale-zz-copilot.js", html);
        Assert.Contains("id=\"cb_copilot\"", html);
        Assert.Contains("'copilot'", html);
        Assert.Contains("cfg.copilot ??= { watchWsl: true, shareSessionTitles: false }", html);
        Assert.Contains("$('copilotWatchWslOption').hidden = osName !== 'windows'", html);
        Assert.Contains("locale-zz-copilot.js", Resource("www/index.html"));
    }

    [Fact]
    public void LocaleProvidesEnglishAndFrenchCopilotKeys()
    {
        var js = Resource("www/locale-zz-copilot.js");
        var start = js.IndexOf("{\n", js.IndexOf("pbNightMerge", StringComparison.Ordinal), StringComparison.Ordinal);
        var end = js.LastIndexOf("}));", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        using var doc = JsonDocument.Parse(js[start..(end + 1)]);
        foreach (var language in new[] { "en", "fr" })
        {
            var locale = doc.RootElement.GetProperty(language);
            foreach (var key in new[] { "s.copilot.title", "s.copilot.hint", "s.copilot.watchWsl", "s.copilot.shareSessionTitles" })
                Assert.False(string.IsNullOrWhiteSpace(locale.GetProperty("strings").GetProperty(key).GetString()));
            Assert.Equal("Copilot", locale.GetProperty("catalog").GetProperty("Copilot").GetString());
        }
    }

    [Fact]
    public void ConfigDefaultsWatchWslTrueAndTitlesFalse()
    {
        var config = new AgentConfig();
        Assert.True(config.Copilot.WatchWsl);
        Assert.False(config.Copilot.ShareSessionTitles);
        Assert.False(config.ShowCopilotQuota());
    }
}
