using Microsoft.AspNetCore.Http;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// The iOS companion reaches the panel's feed proxy over Wi-Fi, and nothing else does. Its "USB" is a loopback pipe the
/// agent dials into the Wi-Fi port, so it never sees the cable exception in <see cref="UsbLink.Allowed"/>; without this
/// entry a place the panel had not cached yet (a new weather location) could only be fetched by the phone itself, and a
/// phone that could not reach Open-Meteo showed "Weather unavailable" for good.
/// </summary>
public class IosFeedProxyTests
{
    [Fact(DisplayName = "the feed proxy is open to the iOS app over Wi-Fi, GET only")]
    public void TheFeedProxyIsOpenToIosOnly()
    {
        var path = new PathString(Lan.FeedProxyPath);
        Assert.True(Lan.AllowedOverLanFor(path, "GET", isIos: true));
        Assert.True(Lan.AllowedOverLanFor(path, "get", isIos: true));
        // the proxy only answers GET, and the list still does not open it to everyone on the network
        Assert.False(Lan.AllowedOverLanFor(path, "POST", isIos: true));
        Assert.False(Lan.AllowedOverLanFor(path, "GET", isIos: false));
        Assert.False(Lan.AllowedOverLan(path));
        // nor to a paired browser, which shares the phone's Wi-Fi list
        Assert.False(BrowserPanel.AllowedForBrowser(path));
    }

    [Fact(DisplayName = "the iOS app gets the proxy with its own key, and only that")]
    public void OnlyThePhoneKeyReachesTheProxyAsIos()
    {
        var lan = new LanConfig { Enabled = true, Token = "phone-key", WebhookToken = "hook-key" };
        Assert.Equal(Lan.LanAccess.Phone, Lan.AuthorizeRequest(lan, "GET", Lan.FeedProxyPath, "", "Bearer phone-key", null, isIos: true));
        Assert.Equal(Lan.LanAccess.Denied, Lan.AuthorizeRequest(lan, "GET", Lan.FeedProxyPath, "", "Bearer hook-key", null, isIos: true));
        Assert.Equal(Lan.LanAccess.Denied, Lan.AuthorizeRequest(lan, "GET", Lan.FeedProxyPath, "", null, null, isIos: true));
        Assert.Equal(Lan.LanAccess.Denied, Lan.AuthorizeRequest(lan, "GET", Lan.FeedProxyPath, "", "Bearer phone-key", null, isIos: false));
        // a foreign origin is refused as everywhere else (the panel runs on its own origin)
        Assert.Equal(Lan.LanAccess.Denied, Lan.AuthorizeRequest(lan, "GET", Lan.FeedProxyPath, "https://evil.example", "Bearer phone-key", null, isIos: true));
        // a sibling path is not the proxy
        Assert.Equal(Lan.LanAccess.Denied, Lan.AuthorizeRequest(lan, "GET", "/api/proxy/x", "", "Bearer phone-key", null, isIos: true));
    }

    [Fact(DisplayName = "the rest of the Wi-Fi list is unchanged for every client")]
    public void TheOtherPathsAreUnchanged()
    {
        foreach (var (path, allowed) in new[]
                 {
                     ("/api/state", true), ("/api/config", true), ("/api/settings", false),
                     ("/api/phone/install", false), ("/api/update/apply", false), ("/api/pair", false),
                 })
        {
            Assert.Equal(allowed, Lan.AllowedOverLanFor(new PathString(path), "GET", isIos: true));
            Assert.Equal(allowed, Lan.AllowedOverLanFor(new PathString(path), "GET", isIos: false));
        }
    }
}
