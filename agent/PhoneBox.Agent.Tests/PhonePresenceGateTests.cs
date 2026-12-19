using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

[CollectionDefinition("Phone presence", DisableParallelization = true)]
public sealed class PhonePresenceCollection { }

/// <summary>
/// Only the phone, on a phone port with its key, says it is there and which app it runs: the local port takes the app's
/// headers from any process on this computer, and a phone that looks connected is sent the AI permission prompts.
/// The real gate on real loopback ports, as in <see cref="BridgeGateTests"/>; run alone, since the presence and the
/// app version are shared by the whole agent.
/// </summary>
[Collection("Phone presence")]
public sealed class PhonePresenceGateTests : IAsyncLifetime
{
    private const string UsbKey = "usb-key-0123456789abcdef0123456789abcdef";
    private const string WifiKey = "wifi-key-0123456789abcdef0123456789abcdef";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "pb-presence-gate-" + Guid.NewGuid());
    private readonly ConfigStore _store;
    private readonly long _lastSeen = Interlocked.Read(ref ApprovalStore.PhoneLastSeen);
    private readonly string? _appVersion = UpdateService.AppVersion;
    private WebApplication? _app;
    private X509Certificate2? _cert;
    private HttpClient? _http;
    private int _local, _usbPort, _wifi;

    public PhonePresenceGateTests()
    {
        Directory.CreateDirectory(_root);
        var config = Path.Combine(_root, "config.json");
        File.WriteAllText(config, "{\"lan\":{\"enabled\":true,\"token\":\"" + WifiKey + "\"}}");
        _store = new ConfigStore(config);
    }

    public async Task InitializeAsync()
    {
        _cert = Lan.Certificate(_root);
        for (var attempt = 0; ; attempt++)
        {
            (_local, _usbPort, _wifi) = (UsbLink.FreeLoopbackPort(), UsbLink.FreeLoopbackPort(), UsbLink.FreeLoopbackPort());
            if (_local == _usbPort || _local == _wifi || _usbPort == _wifi) continue;
            try { _app = await StartAsync(); break; }
            catch (IOException) when (attempt < 5) { /* another process took a port between picking and binding it */ }
        }
        var thumbprint = _cert.Thumbprint;
        _http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            SslOptions = { RemoteCertificateValidationCallback = (_, cert, _, _) => cert is not null && cert.GetCertHashString() == thumbprint },
        }) { Timeout = TimeSpan.FromSeconds(20) };
    }

    private async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, _local);
            k.Listen(IPAddress.Loopback, _usbPort, l => l.UseHttps(_cert!));
            k.Listen(IPAddress.Loopback, _wifi, l => l.UseHttps(_cert!));
        });
        var app = builder.Build();
        var usb = new UsbLink(_usbPort, "pin");
        usb.SetKey("serial1", UsbKey);
        var gate = new RequestGate(_local, [$"http://127.0.0.1:{_local}"], usb, _wifi, _store, _ => false, NullLogger.Instance);
        app.UseRouting();
        app.Use(gate.InvokeAsync);
        app.MapGet("/api/state", (HttpContext ctx) => Results.Json(new { phone = RequestGate.FromPhone(ctx) }));
        await app.StartAsync();
        return app;
    }

    public async Task DisposeAsync()
    {
        Interlocked.Exchange(ref ApprovalStore.PhoneLastSeen, _lastSeen);
        UpdateService.AppVersion = _appVersion;
        _http?.Dispose();
        if (_app is not null) { await _app.StopAsync(); await _app.DisposeAsync(); }
        _cert?.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private async Task<(HttpStatusCode Status, string Body)> Get(string via, string device, string app = "9.9.9", bool ios = false)
    {
        var (url, key) = via switch
        {
            "local" => ($"http://127.0.0.1:{_local}/api/state", null),
            "usb" => ($"https://127.0.0.1:{_usbPort}/api/state", UsbKey),
            _ => ($"https://127.0.0.1:{_wifi}/api/state", WifiKey),
        };
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (key is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        req.Headers.Add("X-PhoneBox-App", app);
        req.Headers.Add("X-PhoneBox-Device", device);
        req.Headers.Add("X-PhoneBox-Model", ios ? "iOS 27.2 iPhone" : "Pixel 9");
        using var res = await _http!.SendAsync(req);
        return (res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    private static string Device() => "dev" + Guid.NewGuid().ToString("N")[..20];

    [Fact]
    public async Task TheLocalPortCannotSayThePhoneIsThere()
    {
        Interlocked.Exchange(ref ApprovalStore.PhoneLastSeen, 0);
        UpdateService.AppVersion = "0.0.1";
        var device = Device();
        var (status, body) = await Get("local", device);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"phone\":false", body);
        Assert.Equal(0, Interlocked.Read(ref ApprovalStore.PhoneLastSeen));
        Assert.False(ApprovalStore.PhoneConnected);
        Assert.Equal("0.0.1", UpdateService.AppVersion);
        // a browser panel on this computer (/panel/?device=) still shows under its device, with no app version
        var seen = Assert.Single(PhoneRegistry.All(), p => p.Id == device);
        Assert.Equal("local", seen.Via);
        Assert.Null(seen.AppVersion);
    }

    [Theory]
    [InlineData("usb")]
    [InlineData("wifi")]
    public async Task ThePhoneWithItsKeyDoes(string via)
    {
        Interlocked.Exchange(ref ApprovalStore.PhoneLastSeen, 0);
        UpdateService.AppVersion = "0.0.1";
        var device = Device();
        var (status, body) = await Get(via, device);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"phone\":true", body);
        Assert.True(ApprovalStore.PhoneConnected);
        Assert.Equal("9.9.9", UpdateService.AppVersion);
        Assert.Equal("9.9.9", Assert.Single(PhoneRegistry.All(), p => p.Id == device).AppVersion);
    }

    [Fact]
    public async Task TheIosAppIsThereButSetsNoAndroidVersion()
    {
        Interlocked.Exchange(ref ApprovalStore.PhoneLastSeen, 0);
        UpdateService.AppVersion = "0.0.1";
        var (status, _) = await Get("usb", Device(), app: "0.1.0", ios: true);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(ApprovalStore.PhoneConnected);
        Assert.Equal("0.0.1", UpdateService.AppVersion);
    }
}
