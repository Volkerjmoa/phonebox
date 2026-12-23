using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;

namespace PhoneBox.Agent;

/// <summary>Read-only Microsoft source for Task board. Only a visible board asks for data.
/// Desktop Settings drives device authorization. Only the protected refresh token survives a restart.</summary>
internal sealed class MicrosoftTodo(string file, IDataProtector protector, HttpClient http, TimeProvider clock) : IDisposable
{
    private const string Authority = "https://login.microsoftonline.com/common/oauth2/v2.0/";
    private const string Lists = "https://graph.microsoft.com/v1.0/me/todo/lists";
    private const string Scope = "offline_access Tasks.Read";
    // An owner registration could supply a default here. A user's own app always takes precedence.
    private static readonly Guid? DefaultClientId = null;
    private sealed record Login(Guid Client, string Refresh);
    private sealed record Pending(Guid Client, Guid Attempt, string Code, DateTimeOffset Until, int Interval);
    internal sealed record Card(string Name, string List, DateOnly? Date, bool Star, bool Done, string? Completed);
    private readonly SemaphoreSlim gate = new(1);
    private Pending? pending;
    private DateTimeOffset nextPoll, renew, nextRead;
    private string? access;
    private Card[]? cards;
    private DateTimeOffset Now => clock.GetUtcNow();

    public void Dispose() => http.Dispose();

    private void Clear()
    {
        pending = null;
        access = null;
        cards = null;
        nextRead = default;
    }

    private void Save(Login login)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + "." + Guid.NewGuid();
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            var bytes = protector.Protect(JsonSerializer.SerializeToUtf8Bytes(login));
            using (var stream = new FileStream(temp, options)) stream.Write(bytes);
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }

    private async Task<JsonNode> Identity(string endpoint, Dictionary<string, string> fields, CancellationToken ct)
    {
        using var body = new FormUrlEncodedContent(fields);
        using var response = await http.PostAsync(Authority + endpoint, body, ct);
        // A pending sign-in and an expired grant are both returned as HTTP 400.
        if (response.StatusCode != HttpStatusCode.BadRequest) response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonNode>(ct) ?? throw new InvalidDataException();
    }

    private void Accept(Guid client, JsonNode token, string? previous = null)
    {
        var refresh = (string?)token["refresh_token"] ?? previous;
        var bearer = (string?)token["access_token"];
        if (string.IsNullOrEmpty(refresh) || string.IsNullOrEmpty(bearer)) throw new InvalidDataException();
        if (refresh != previous) Save(new Login(client, refresh));
        // Refreshing the existing account must not cancel another sign-in awaiting confirmation.
        cards = null;
        nextRead = default;
        access = bearer;
        renew = Now.AddSeconds(((int?)token["expires_in"] ?? 60) - 60);
    }

    // Settings receives the short user code once. The device code and both tokens stay private.
    internal async Task<IResult> Account(string action, Guid? client, Guid? attempt, CancellationToken ct)
    {
        if (action == "status") return Results.Json(new { connected = File.Exists(file) });
        await gate.WaitAsync(ct);
        try
        {
            if (action == "disconnect")
            {
                File.Delete(file);
                Clear();
                return Results.Json(new { connected = false });
            }
            if (action == "connect" && (client ?? DefaultClientId) is Guid id && id != Guid.Empty)
            {
                var result = await Identity("devicecode", new() { ["client_id"] = id.ToString(), ["scope"] = Scope }, ct);
                var userCode = (string?)result["user_code"];
                var code = (string?)result["device_code"];
                if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(userCode)) return Results.BadRequest();
                pending = new(id, Guid.NewGuid(), code, Now.AddSeconds((int)result["expires_in"]!),
                    Math.Max(5, (int?)result["interval"] ?? 5));
                nextPoll = Now.AddSeconds(pending.Interval);
                return Results.Json(new { userCode, attempt = pending.Attempt, interval = pending.Interval });
            }
            if (action != "poll" || pending is not { } p || p.Attempt != attempt) return Results.BadRequest();
            if (p.Until <= Now) { pending = null; return Results.BadRequest(); }
            if (Now < nextPoll) return Results.Json(new { interval = p.Interval });
            nextPoll = Now.AddSeconds(p.Interval);
            var token = await Identity("token", new()
            {
                ["client_id"] = p.Client.ToString(), ["device_code"] = p.Code,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code"
            }, ct);
            var error = (string?)token["error"];
            if (error == "slow_down")
            {
                pending = p with { Interval = p.Interval + 5 };
                nextPoll = Now.AddSeconds(pending.Interval);
                return Results.Json(new { interval = pending.Interval });
            }
            if (error == "authorization_pending") return Results.Json(new { interval = p.Interval });
            pending = null;
            if (error != null) return Results.BadRequest();
            Accept(p.Client, token);
            return Results.Json(new { connected = true });
        }
        catch (Exception) { return Results.StatusCode(502); } // Never relay identity errors or credentials.
        finally { gate.Release(); }
    }

    internal static string? View(AgentConfig config, string? device, string? key)
    {
        var board = PanelWidgets.Find(config, device, key, TrelloMonitor.WidgetType);
        return board?.Str("source") == "todo" ? board.Str("view") ?? "all" : null;
    }

    internal async Task<IResult> Panel(Func<string?> view, CancellationToken ct)
    {
        if (view() == null) return Results.NotFound();
        await gate.WaitAsync(ct);
        try
        {
            if (view() == null) return Results.NotFound();
            if (!File.Exists(file)) return Results.Json(new { enabled = false });
            if (Now >= nextRead)
            {
                nextRead = Now.AddMinutes(1); // back off on failures, including failed refreshes
                cards = null;
                if (access == null || Now >= renew)
                {
                    var login = JsonSerializer.Deserialize<Login>(protector.Unprotect(File.ReadAllBytes(file)))!;
                    var token = await Identity("token", new()
                    {
                        ["client_id"] = login.Client.ToString(), ["grant_type"] = "refresh_token",
                        ["refresh_token"] = login.Refresh, ["scope"] = Scope
                    }, ct);
                    if ((string?)token["error"] == "invalid_grant")
                    {
                        File.Delete(file);
                        access = null;
                        return Results.Json(new { enabled = false });
                    }
                    Accept(login.Client, token, login.Refresh);
                }
                if (view() == null) return Results.NotFound();
                cards = await Read(http, access!, ct, () => view() != null);
                nextRead = Now.AddMinutes(5);
            }
            if (view() is not { } selected) return Results.NotFound();
            if (cards == null) return Results.StatusCode(503);
            var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
            var shown = Filter(cards, selected, today).Take(200)
                .Select(c => new { name = c.Name, list = c.List, date = c.Date, star = c.Star, done = c.Done });
            return Results.Json(new { enabled = true, snapshot = new { connected = true, cards = shown } });
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            access = null;
            nextRead = Now.AddMinutes(1);
            return Results.StatusCode(503);
        }
        catch (Exception)
        {
            nextRead = Now.AddMinutes(1);
            return Results.StatusCode(502);
        }
        finally { gate.Release(); }
    }

    internal static IEnumerable<Card> Filter(Card[] tasks, string view, DateOnly today)
    {
        if (view == "completed") return tasks.Where(t => t.Done).OrderByDescending(t => t.Completed, StringComparer.Ordinal);
        return tasks.Where(t => !t.Done && (view switch
        {
            "today" => t.Date == today,
            "important" => t.Star,
            "planned" => t.Date != null,
            _ => true
        })).OrderBy(t => t.Date ?? DateOnly.MaxValue).ThenByDescending(t => t.Star);
    }

    internal static async Task<Card[]> Read(HttpClient client, string token, CancellationToken ct, Func<bool>? active = null)
    {
        async Task<List<T>> Pages<T>(string path, Func<JsonNode, T> project)
        {
            // Some personal accounts reject $select. Retain only the fields needed for the board.
            string? next = path + "?$top=100";
            var endpoint = new Uri(path);
            var items = new List<T>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (next != null)
            {
                if (!Uri.TryCreate(next, UriKind.Absolute, out var uri) ||
                    uri.GetLeftPart(UriPartial.Authority) != "https://graph.microsoft.com" ||
                    Uri.UnescapeDataString(uri.AbsolutePath) != Uri.UnescapeDataString(endpoint.AbsolutePath) ||
                    !seen.Add(next) || seen.Count > 100)
                    throw new InvalidDataException();
                if (active?.Invoke() == false) throw new OperationCanceledException();
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await client.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();
                var page = await response.Content.ReadFromJsonAsync<JsonNode>(ct);
                foreach (var row in page!["value"]!.AsArray()) items.Add(project(row!));
                next = (string?)page["@odata.nextLink"];
            }
            return items;
        }

        var lists = await Pages(Lists, r => (Id: (string)r["id"]!, Name: (string)r["displayName"]!));
        using var slots = new SemaphoreSlim(4);
        var groups = await Task.WhenAll(lists.Select(async source =>
        {
            if (string.IsNullOrEmpty(source.Id) || source.Id is "." or "..") throw new InvalidDataException();
            await slots.WaitAsync(ct);
            try
            {
                return await Pages(Lists + "/" + Uri.EscapeDataString(source.Id) + "/tasks", r =>
                {
                    var due = ((string?)r["dueDateTime"]?["dateTime"])?.Split('T')[0];
                    return new Card((string?)r["title"] ?? "", source.Name,
                        DateOnly.TryParseExact(due, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
                        (string?)r["importance"] == "high", (string?)r["status"] == "completed",
                        (string?)r["completedDateTime"]?["dateTime"]);
                });
            }
            finally { slots.Release(); }
        }));
        return groups.SelectMany(g => g).ToArray();
    }
}
