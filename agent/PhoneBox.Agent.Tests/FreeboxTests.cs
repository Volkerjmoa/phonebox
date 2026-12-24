using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>The Internet box widget's Freebox reader, against made-up answers in the shape Freebox OS's documentation gives.</summary>
public sealed class FreeboxTests
{
    private const string AppToken = "app-token-secret", Mac = "00:11:22:33:44:55";

    private sealed class Box : HttpMessageHandler
    {
        private static int _writes;
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "phonebox-freebox-" + Guid.NewGuid().ToString("N"));
        public readonly ConfigStore Config;
        public readonly FreeboxMonitor Monitor;
        public readonly List<(string Method, string Path, string? Session, string Body)> Calls = [];
        public readonly Dictionary<string, string> Answers = new()
        {
            ["connection/"] = """{"state":"up","type":"ethernet","media":"ftth","rate_down":1000000,"rate_up":50000,"bandwidth_down":5000000000,"bandwidth_up":900000000,"bytes_down":10,"bytes_up":20,"ipv4":"203.0.113.9","ipv6":"2001:db8::9"}""",
            ["connection/ftth/"] = """{"link":true,"sfp_has_signal":true,"sfp_has_power_report":true,"sfp_pwr_rx":-1740,"sfp_pwr_tx":210,"sfp_serial":"SERIAL"}""",
            ["system/"] = """{"firmware_version":"4.9","mac":"AA:AA:AA:AA:AA:AA","serial":"SERIAL","uptime_val":3600,"sensors":[{"id":"cpu","name":"CPU","value":61},{"id":"sw","name":"Switch","value":48}],"fans":[{"id":"f","name":"Fan 1","value":1500}],"model_info":{"pretty_name":"Freebox v8"}}""",
            ["lan/browser/interfaces/"] = """[{"name":"pub","host_count":3},{"name":"../system","host_count":1}]""",
            ["lan/browser/pub/"] = """
                [{"primary_name":"TV","host_type":"television","active":true,"l2ident":{"id":"00:11:22:33:44:55","type":"mac_address"},"last_activity":1700000000},
                 {"primary_name":"PC","host_type":"workstation","active":true,"l2ident":{"id":"AA:BB"},"access_point":{"connectivity_type":"ethernet","tx_rate":900,"rx_rate":5}},
                 {"primary_name":"Gone","active":false,"l2ident":{"id":"CC:DD"},"last_activity":1600000000,"access_point":{"connectivity_type":"wifi","tx_rate":7}}]
                """,
            ["wifi/ap/"] = """[{"id":0,"name":"5G","status":{"state":"active","channel_width":"80","primary_channel":44},"config":{"band":"5g"}}]""",
            ["wifi/ap/0/stations/"] = """[{"mac":"00:11:22:33:44:55","tx_rate":4000,"rx_rate":300,"tx_bytes":9,"rx_bytes":8,"signal":-50,"conn_duration":60,"last_tx":{"bitrate":8660}}]""",
            ["switch/status/"] = """[{"id":2,"link":"down","speed":"10"},{"id":1,"link":"up","speed":"1000","duplex":"full","mac_list":[{"mac":"AA:BB","hostname":"PC"}]}]""",
            ["switch/port/1/stats"] = """{"tx_bytes_rate":900,"rx_bytes_rate":5,"rx_err_packets":3}""",
        };
        public Func<string, string?>? Refuse;
        public Func<string, Task>? Before; // holds an answer back
        public string Version = """{"api_version":"16.1","box_model_name":"Freebox v8 (r1)","uid":"UID"}""", PairStatus = "pending";
        public long Clock = 1_000_000;
        private int _sessions;

        public Box(object? options = null, bool enabled = true, bool page = true, bool token = true, HttpMessageHandler? handler = null)
        {
            Directory.CreateDirectory(_dir);
            Write(options, enabled, page);
            Config = new ConfigStore(Path.Combine(_dir, "config.json"));
            Monitor = new(Config, NullLogger<FreeboxMonitor>.Instance, handler ?? this, () => Clock);
            if (token) File.WriteAllText(Monitor.TokenPath, JsonSerializer.Serialize(new { AppToken }));
        }

        public void Write(object? options, bool enabled = true, bool page = true)
        {
            var path = Path.Combine(_dir, "config.json");
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                isp = new { freebox = new { enabled } },
                pages = new[] { new { id = "p1", title = "P", enabled = page, widgets = new[] { new { id = "w1", type = "isp", x = 0, y = 0, w = 4, h = 3, options = options ?? new { } } } },
                    new { id = "p2", title = "Other", enabled = true, widgets = new[] { new { id = "w2", type = "clock", x = 0, y = 0, w = 4, h = 3, options = (object)new { } } } } },
            }));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(Interlocked.Increment(ref _writes)));
        }

        public string Challenge => "challenge" + _sessions;
        public void EndSession() => _sessions++;
        private string Current => "session" + _sessions;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Assert.Equal("https://mafreebox.freebox.fr", r.RequestUri!.GetLeftPart(UriPartial.Authority));
            var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            var session = r.Headers.TryGetValues("X-Fbx-App-Auth", out var a) ? a.Single() : null;
            var path = r.RequestUri.AbsolutePath;
            lock (Calls) Calls.Add((r.Method.Method, r.RequestUri.PathAndQuery, session, body));
            if (path == "/api_version") return Json(Version);
            Assert.StartsWith("/api/v16/", path);
            path = path["/api/v16/".Length..];
            if (Before is not null) await Before(path);
            if (Refuse?.Invoke(path) is { } code) return Fail(code);
            if (path == "login/") return Ok($$"""{"logged_in":false,"challenge":"{{Challenge}}"}""");
            if (path == "login/authorize/") return Ok("""{"app_token":"granted-token","track_id":42}""");
            if (path == "login/authorize/42") return Ok($$"""{"status":"{{PairStatus}}","challenge":"c"}""");
            if (path == "login/session/")
            {
                var proof = Convert.ToHexStringLower(HMACSHA1.HashData(Encoding.UTF8.GetBytes(AppToken), Encoding.UTF8.GetBytes(Challenge)));
                return JsonDocument.Parse(body).RootElement.GetProperty("password").GetString() == proof ? Ok($$"""{"session_token":"{{Current}}"}""") : Fail("invalid_token");
            }
            if (session != Current) return Fail("auth_required");
            return Answers.TryGetValue(path, out var answer) ? Ok(answer) : Fail("noent");
        }

        private static HttpResponseMessage Json(string text, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        private static HttpResponseMessage Ok(string result) => Json($$"""{"success":true,"result":{{result}}}""");
        private static HttpResponseMessage Fail(string code) => Json($$"""{"success":false,"error_code":"{{code}}","msg":"no"}""", HttpStatusCode.Forbidden);

        public async Task<(FreeboxAnswer Answer, JsonElement Data, string Text)> Ask(string? show = null)
        {
            var a = await Monitor.Snapshot(show, CancellationToken.None);
            var text = JsonSerializer.Serialize(a, JsonSerializerOptions.Web);
            return (a, JsonDocument.Parse(text).RootElement.GetProperty("data"), text);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Overview_sums_up_the_box_and_only_reads()
    {
        using var box = new Box();
        var (a, d, _) = await box.Ask();
        Assert.Equal("ok", a.State);
        Assert.Equal((1_000_000, 50_000, 2, 3600, 61), (d.GetProperty("rateDown").GetInt32(), d.GetProperty("rateUp").GetInt32(), d.GetProperty("online").GetInt32(), d.GetProperty("uptime").GetInt32(), d.GetProperty("temp").GetInt32()));
        Assert.Equal("Freebox v8", d.GetProperty("model").GetString());
        // the only thing sent with a body is the sign-in, and the token itself is never sent
        Assert.Equal(["/api/v16/login/session/"], box.Calls.Where(c => c.Method != "GET").Select(c => c.Path));
        Assert.DoesNotContain(box.Calls, c => c.Body.Contains(AppToken) || c.Path.Contains(AppToken) || c.Session == AppToken);
        // the box's answer cannot put a path of its own in a request
        Assert.DoesNotContain(box.Calls, c => c.Path.Contains("..") || c.Path.EndsWith("browser/system/"));
    }

    [Fact]
    public async Task Devices_get_their_own_figures_from_the_device_side()
    {
        using var box = new Box(new { show = "devices", offline = true });
        var devices = (await box.Ask("devices")).Data.GetProperty("devices").EnumerateArray().ToList();
        Assert.Equal(["TV", "PC", "Gone"], devices.Select(x => x.GetProperty("name").GetString()));
        Assert.Equal(("wifi", 4000, 300, -50, 866), (devices[0].GetProperty("link").GetString(), devices[0].GetProperty("down").GetInt32(), devices[0].GetProperty("up").GetInt32(), devices[0].GetProperty("signal").GetInt32(), devices[0].GetProperty("linkRate").GetInt32()));
        Assert.Equal(("ethernet", 900), (devices[1].GetProperty("link").GetString(), devices[1].GetProperty("down").GetInt32()));
        Assert.Equal(JsonValueKind.Null, devices[2].GetProperty("down").ValueKind); // not the last figure of a device that left
        Assert.Equal(1_600_000_000_000, devices[2].GetProperty("seen").GetInt64());
    }

    [Fact]
    public async Task Public_addresses_need_the_widgets_option()
    {
        using var box = new Box(new { show = "connection" });
        var (_, d, text) = await box.Ask("connection");
        Assert.DoesNotContain("203.0.113.9", text);
        Assert.Equal(-17.4, d.GetProperty("fibre").GetProperty("rx").GetDouble());
        box.Write(new { show = "connection", ip = true });
        Assert.Equal("203.0.113.9", (await box.Ask("connection")).Data.GetProperty("ipv4").GetString());
    }

    [Theory]
    [InlineData("overview"), InlineData("connection"), InlineData("devices")]
    public async Task No_view_carries_a_secret_or_a_hardware_address(string show)
    {
        using var box = new Box(new { show, ip = true });
        var (a, _, text) = await box.Ask(show);
        Assert.Equal("ok", a.State);
        foreach (var secret in new[] { AppToken, "session0", Mac, "AA:AA", "AA:BB", "SERIAL", "UID" }) Assert.DoesNotContain(secret, text);
    }

    [Fact]
    public async Task Nothing_is_asked_unless_it_is_on_connected_and_shown()
    {
        foreach (var (box, show, state) in new[] { (new Box(enabled: false), "overview", "off"), (new Box(page: false), "overview", "off"), (new Box(), "devices", "off"), (new Box(token: false), "overview", "setup") })
            using (box)
            {
                Assert.Equal(state, (await box.Ask(show)).Answer.State);
                Assert.Empty(box.Calls);
            }
    }

    [Fact]
    public async Task An_answer_is_shared_and_an_ended_session_is_opened_again()
    {
        using var box = new Box();
        await box.Ask();
        var calls = box.Calls.Count;
        await box.Ask();
        Assert.Equal(calls, box.Calls.Count);
        box.EndSession();
        box.Clock += FreeboxMonitor.LiveMs;
        Assert.Equal("ok", (await box.Ask()).Answer.State);
        Assert.Equal(2, box.Calls.Count(c => c.Path.EndsWith("login/session/")));
    }

    [Theory]
    [InlineData("invalid_token", "auth", FreeboxMonitor.RefusedMs), InlineData("ratelimited", "rate", FreeboxMonitor.RefusedMs), InlineData("apps_denied", "appsDenied", FreeboxMonitor.RefusedMs)]
    public async Task A_refused_sign_in_leaves_the_box_alone_for_a_while(string code, string kind, long wait)
    {
        using var box = new Box { Refuse = p => p == "login/session/" ? code : null };
        Assert.Equal(kind, (await box.Ask()).Answer.ErrorKind);
        var calls = box.Calls.Count;
        box.Clock += wait - 1;
        Assert.Equal(kind, (await box.Ask()).Answer.ErrorKind);
        Assert.Equal(calls, box.Calls.Count);
        box.Refuse = null;
        box.Clock += 1;
        Assert.Equal("ok", (await box.Ask()).Answer.State);
    }

    [Fact]
    public async Task A_missing_part_leaves_the_rest_and_another_device_is_named()
    {
        using var box = new Box(new { show = "devices" });
        box.Answers.Remove("wifi/ap/");
        box.Answers.Remove("switch/status/");
        Assert.Equal(2, (await box.Ask("devices")).Data.GetProperty("online").GetInt32());
        box.Answers.Remove("connection/");
        box.Write(new { show = "connection" });
        Assert.Equal("missing", (await box.Ask("connection")).Answer.ErrorKind);
        box.Write(new { show = "devices" });
        Assert.Equal("ok", (await box.Ask("devices")).Answer.State); // a view the box lacks does not stop the others
        using var other = new Box { Version = "{}" };
        Assert.Equal("notFreebox", (await other.Ask()).Answer.ErrorKind);
        using var old = new Box { Version = """{"api_version":"3.0"}""" };
        Assert.Equal("version", (await old.Ask()).Answer.ErrorKind);
    }

    [Fact]
    public async Task Pairing_waits_for_the_box_then_keeps_the_token_out_of_the_answers()
    {
        using var box = new Box(token: false);
        Assert.Equal(new FreeboxPairing(false, "none", null), await box.Monitor.Pairing(default));
        Assert.Equal("pending", (await box.Monitor.Pair(default)).State);
        Assert.Equal("pending", (await box.Monitor.Pairing(default)).State);
        Assert.False(File.Exists(box.Monitor.TokenPath)); // not before someone accepted
        box.PairStatus = "granted";
        Assert.Equal(new FreeboxPairing(true, "granted", null), await box.Monitor.Pairing(default));
        Assert.Contains("granted-token", File.ReadAllText(box.Monitor.TokenPath));
        await box.Monitor.Disconnect();
        Assert.False(File.Exists(box.Monitor.TokenPath));
        Assert.Equal("setup", (await box.Ask()).Answer.State);
    }

    [Theory]
    [InlineData("denied"), InlineData("timeout")]
    public async Task A_refused_or_forgotten_request_changes_nothing(string status)
    {
        using var box = new Box { PairStatus = status };
        await box.Monitor.Pair(default);
        Assert.Equal(new FreeboxPairing(true, status, null), await box.Monitor.Pairing(default));
        Assert.Contains(AppToken, File.ReadAllText(box.Monitor.TokenPath)); // the access it already had
    }

    [Fact]
    public async Task Devices_that_left_need_the_widgets_option()
    {
        using var box = new Box(new { show = "devices" });
        var (_, d, text) = await box.Ask("devices");
        Assert.DoesNotContain("Gone", text);
        Assert.Equal((2, 3), (d.GetProperty("devices").GetArrayLength(), d.GetProperty("total").GetInt32()));
    }

    [Theory]
    [InlineData("login/authorize/"), InlineData("login/authorize/42")]
    public async Task Forgetting_wins_over_an_older_request_still_waiting_for_the_box(string held)
    {
        using var box = new Box { PairStatus = "granted" };
        TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously), go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (held != "login/authorize/") await box.Monitor.Pair(default);
        box.Before = async path => { if (path == held) { reached.TrySetResult(); await go.Task; } };
        var older = held == "login/authorize/" ? box.Monitor.Pair(default) : box.Monitor.Pairing(default);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await box.Monitor.Disconnect();
        go.SetResult();
        Assert.Equal(new FreeboxPairing(false, "none", null), await older);
        Assert.Equal(new FreeboxPairing(false, "none", null), await box.Monitor.Pairing(default)); // nothing left to be granted
        Assert.False(File.Exists(box.Monitor.TokenPath));
    }

    [Fact]
    public async Task Connecting_right_after_Forget_is_kept()
    {
        using var box = new Box { PairStatus = "granted" };
        TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously), go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        box.Before = async path => { if (path == "connection/") { reached.TrySetResult(); await go.Task; } };
        var reading = box.Ask(); // a widget's read under way, which Forget waits for
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var forget = box.Monitor.Disconnect();
        Assert.False(File.Exists(box.Monitor.TokenPath)); // at once, whatever is being read
        var connect = box.Monitor.Pair(default);
        go.SetResult();
        await forget;
        Assert.Equal("setup", (await reading).Answer.State);
        Assert.Equal(new FreeboxPairing(false, "pending", null), await connect);
        Assert.Equal(new FreeboxPairing(true, "granted", null), await box.Monitor.Pairing(default));
        Assert.Contains("granted-token", File.ReadAllText(box.Monitor.TokenPath));
    }

    [Fact]
    public async Task Forget_also_deletes_what_an_interrupted_save_left()
    {
        using var box = new Box();
        File.WriteAllText(box.Monitor.TokenPath + ".tmp", AppToken);
        await box.Monitor.Disconnect();
        Assert.False(File.Exists(box.Monitor.TokenPath) || File.Exists(box.Monitor.TokenPath + ".tmp"));
    }

    [Fact]
    public async Task A_leftover_that_cannot_be_deleted_does_not_stop_Forget()
    {
        using var box = new Box();
        Assert.Equal("ok", (await box.Ask()).Answer.State);
        Directory.CreateDirectory(box.Monitor.TokenPath + ".tmp"); // as a file another program holds
        await box.Monitor.Disconnect();
        Assert.False(File.Exists(box.Monitor.TokenPath));
        Assert.Equal("setup", (await box.Ask()).Answer.State);
    }

    [Fact]
    public async Task A_save_that_fails_half_way_leaves_no_second_file()
    {
        using var box = new Box(token: false) { PairStatus = "granted" };
        Directory.CreateDirectory(box.Monitor.TokenPath); // the new file is written, but cannot take its place
        await box.Monitor.Pair(default);
        Assert.Equal(new FreeboxPairing(false, "error", "storage"), await box.Monitor.Pairing(default));
        Assert.False(File.Exists(box.Monitor.TokenPath + ".tmp"));
    }

    [Fact]
    public async Task A_failed_save_keeps_the_access_before_and_is_tried_again()
    {
        using var box = new Box { PairStatus = "granted" };
        await box.Monitor.Pair(default);
        Directory.CreateDirectory(box.Monitor.TokenPath + ".tmp"); // in the way of the new file
        Assert.Equal(new FreeboxPairing(true, "error", "storage"), await box.Monitor.Pairing(default));
        Assert.Contains(AppToken, File.ReadAllText(box.Monitor.TokenPath));
        Directory.Delete(box.Monitor.TokenPath + ".tmp");
        Assert.Equal("granted", (await box.Monitor.Pairing(default)).State);
        Assert.Contains("granted-token", File.ReadAllText(box.Monitor.TokenPath));
        Assert.False(File.Exists(box.Monitor.TokenPath + ".tmp"));
        if (OperatingSystem.IsWindows())
        {
            var acl = new FileInfo(box.Monitor.TokenPath).GetAccessControl();
            Assert.True(acl.AreAccessRulesProtected); // nothing inherited from the folder
            Assert.Single(acl.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Cast<object>());
        }
        else Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(box.Monitor.TokenPath));
    }

    [Fact]
    public async Task An_older_boxs_temperature_and_name()
    {
        using var box = new Box();
        box.Answers["system/"] = """{"uptime_val":5,"temp_cpum":55,"temp_sw":44,"fan_rpm":2000}""";
        var d = (await box.Ask()).Data;
        Assert.Equal((55, "Freebox v8 (r1)"), (d.GetProperty("temp").GetInt32(), d.GetProperty("model").GetString()));
    }

    private static string Route(int port) => $"https://mafreebox.freebox.fr:{port}/api_version";

    [Theory]
    [InlineData("212.27.38.253"), InlineData("100.64.0.1"), InlineData("2a01:e00::1"), InlineData(null)]
    public async Task A_public_address_is_refused_before_connecting(string? router)
    {
        using var http = new HttpClient(FreeboxMonitor.NewHandler(() => router is null ? [] : [IPAddress.Parse(router)]));
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(Route(443)));
        Assert.IsType<KlipperMonitor.NotLocalException>(e.InnerException);
        using var box = new Box(handler: FreeboxMonitor.NewHandler(() => router is null ? [] : [IPAddress.Parse(router)]));
        Assert.Equal("notLocal", (await box.Ask()).Answer.ErrorKind);
    }

    [Fact]
    public async Task The_router_is_connected_to_at_its_own_address_and_gets_nothing_without_the_boxs_certificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=mafreebox.freebox.fr", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("mafreebox.freebox.fr");
        request.CertificateExtensions.Add(names.Build());
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
        using var router = new TcpListener(IPAddress.Loopback, 0);
        router.Start();
        var served = Task.Run(async () =>
        {
            using var client = await router.AcceptTcpClientAsync(); // the name leads elsewhere: only the given address leads here
            await using var tls = new SslStream(client.GetStream());
            try
            {
                await tls.AuthenticateAsServerAsync(certificate);
                return await tls.ReadAsync(new byte[1]);
            }
            catch (Exception x) when (x is IOException or AuthenticationException) { return 0; }
        });
        using var http = new HttpClient(FreeboxMonitor.NewHandler(() => [IPAddress.Parse("212.27.38.253"), IPAddress.Loopback]));
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(Route(((IPEndPoint)router.LocalEndpoint).Port)));
        Assert.IsType<AuthenticationException>(e.InnerException);
        Assert.Equal(0, await served.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void The_phone_can_read_a_view_but_not_connect_the_box()
    {
        Assert.True(Lan.AllowedOverLan(new PathString("/api/isp")));
        Assert.False(Lan.AllowedOverLan(new PathString("/api/isp/freebox/pair")));
        Assert.DoesNotContain("freebox", JsonSerializer.Serialize(new AgentConfig().ToPublic(), JsonSerializerOptions.Web), StringComparison.OrdinalIgnoreCase);
    }
}
