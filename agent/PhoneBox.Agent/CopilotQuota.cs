using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace PhoneBox.Agent;

public sealed record CopilotAccount(string Id, string Login, string Host, bool IsDefault);

internal sealed class CopilotQuota
{
    internal sealed record CachedQuota(CopilotAccount Account, QuotaProvider Provider);
    private static readonly string CopilotDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".copilot");
    internal string DataDbPath { get; init; } = Path.Combine(CopilotDir, "data.db");
    internal string ConfigPath { get; init; } = Path.Combine(CopilotDir, "config.json");
    internal string LastGoodPath { get; init; } = Path.Combine(AppPaths.LocalDir, "copilot-quota.json");
    internal Func<string, string?>? ReadCredential { get; init; }
    internal Func<string, string?>? ReadMacKeychain { get; init; }
    internal HttpMessageHandler? HttpHandler { get; init; }

    private HttpClient? _http;
    private QuotaProvider? _last;
    internal CopilotAccount? Account { get; private set; }
    private bool _loaded;
    private long _next;
    private int _failures;
    internal TimeSpan? LastRetryAfter { get; private set; }

    internal async Task<QuotaProvider?> TickAsync(long nowMs, CancellationToken ct, bool scheduled = true)
    {
        var accounts = ReadAccounts(DataDbPath);
        var account = accounts.FirstOrDefault();
        if (!_loaded || !SameAccount(Account, account))
        {
            _loaded = true;
            Account = account;
            _last = LoadCache(account)?.Provider;
            _next = 0;
            _failures = 0;
        }
        if (scheduled && nowMs < _next) return _last;
        LastRetryAfter = null;
        if (account is null) return Error("GitHub Copilot non connecté");
        string endpoint;
        try { endpoint = EndpointFor(account.Host); }
        catch (ArgumentException) { return Error("Hôte GitHub Copilot invalide"); }

        var tokens = new List<string>();
        if (OperatingSystem.IsWindows() || ReadCredential is not null)
        {
            var read = ReadCredential ?? ReadWindowsCredential;
            foreach (var target in CredentialTargets(account, accounts))
                if (read(target) is { } token && !string.IsNullOrWhiteSpace(token)) tokens.Add(token.Trim());
        }
        if (OperatingSystem.IsMacOS() || ReadMacKeychain is not null)
        {
            var token = (ReadMacKeychain ?? ReadMacCredential)(account.Login);
            if (!string.IsNullOrWhiteSpace(token)) tokens.Add(token.Trim());
        }
        try { if (File.Exists(ConfigPath)) tokens.AddRange(TokensFromConfig(await File.ReadAllTextAsync(ConfigPath, ct), account)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (tokens.Count == 0) return Error("GitHub Copilot non connecté");

        _http ??= new HttpClient(HttpHandler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            SslOptions = { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }
        }) { Timeout = TimeSpan.FromSeconds(15) };
        var refused = false;
        foreach (var token in tokens.Distinct(StringComparer.Ordinal))
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                try { request.Headers.Authorization = new AuthenticationHeaderValue("token", token); }
                catch (FormatException) { continue; }
                request.Headers.Accept.ParseAdd("application/json");
                request.Headers.TryAddWithoutValidation("Editor-Version", "vscode/1.96.2");
                request.Headers.TryAddWithoutValidation("Editor-Plugin-Version", "copilot-chat/0.26.7");
                request.Headers.UserAgent.ParseAdd("GitHubCopilotChat/0.26.7");
                request.Headers.TryAddWithoutValidation("X-Github-Api-Version", "2025-04-01");
                using var response = await _http.SendAsync(request, ct);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { refused = true; continue; }
                if ((int)response.StatusCode == 429 || (int)response.StatusCode >= 500)
                {
                    LastRetryAfter = QuotaMonitor.RetryAfter(response);
                    var retry = LastRetryAfter?.TotalMilliseconds ?? 0;
                    var delay = Math.Max(Math.Min(900_000L, 60_000L << Math.Min(_failures++, 4)), Math.Min(900_000, retry));
                    _next = nowMs + (long)delay;
                    return Error("Quota GitHub Copilot temporairement indisponible");
                }
                if (!response.IsSuccessStatusCode) { _next = nowMs + 60_000; return Error("Échec du quota GitHub Copilot"); }
                var parsed = Parse(await response.Content.ReadAsStringAsync(ct), account, nowMs);
                if (parsed is null) { _next = nowMs + 60_000; return Error("Réponse du quota GitHub Copilot illisible"); }
                _last = parsed;
                _failures = 0;
                _next = nowMs + 180_000;
                SaveCache(account, parsed);
                return parsed;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or FormatException or IOException)
            {
                _next = nowMs + 60_000;
                return Error("Échec du quota GitHub Copilot");
            }
        }
        _next = nowMs + 180_000;
        return Error(refused ? "Reconnectez GitHub Copilot" : "GitHub Copilot non connecté");
    }

    private QuotaProvider Error(string message) => _last = (_last ?? new QuotaProvider("copilot", "GitHub Copilot", "GitHub Copilot", [], null, null, null)) with { Error = message };

    internal static bool SameAccount(CopilotAccount? a, CopilotAccount? b) => a is null ? b is null : b is not null &&
        string.Equals(a.Id, b.Id, StringComparison.Ordinal) && string.Equals(a.Login, b.Login, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase);

    internal CachedQuota? LoadCache() => LoadCache(ReadAccounts(DataDbPath).FirstOrDefault());

    private CachedQuota? LoadCache(CopilotAccount? account)
    {
        if (account is null || string.IsNullOrWhiteSpace(account.Id) || string.IsNullOrWhiteSpace(account.Login) || string.IsNullOrWhiteSpace(account.Host)) return null;
        try
        {
            var cached = JsonSerializer.Deserialize<CachedQuota>(File.ReadAllText(LastGoodPath), ConfigStore.WriteOpts);
            return cached is { Account: not null, Provider: { Id: "copilot", Name: not null, Plan: not null, UpdatedAt: not null, Limits: not null } }
                && cached.Provider.Limits.All(limit => limit is not null && !string.IsNullOrWhiteSpace(limit.Label) && !string.IsNullOrWhiteSpace(limit.Severity))
                && SameAccount(cached.Account, account)
                ? cached with { Provider = cached.Provider with { Error = null } } : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    private void SaveCache(CopilotAccount account, QuotaProvider provider)
    {
        var tmp = $"{LastGoodPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(LastGoodPath))!);
            AppPaths.WriteAllTextPrivate(tmp, JsonSerializer.Serialize(new CachedQuota(account, provider), ConfigStore.WriteOpts));
            File.Move(tmp, LastGoodPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(tmp); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static IReadOnlyList<CopilotAccount> ReadAccounts(string dbPath)
    {
        try
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly }.ToString());
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT id, login, host, is_default FROM accounts ORDER BY is_default DESC";
            using var reader = cmd.ExecuteReader();
            var accounts = new List<CopilotAccount>();
            while (reader.Read())
                if (!reader.IsDBNull(0) && !reader.IsDBNull(1) && !reader.IsDBNull(2))
                    accounts.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), !reader.IsDBNull(3) && reader.GetInt64(3) == 1));
            return accounts;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException or InvalidCastException) { return []; }
    }

    internal static string? DecodeCredentialBlob(byte[]? blob)
    {
        if (blob is null || blob.Length == 0) return null;
        var value = Encoding.Unicode.GetString(blob).Trim('\uFEFF', '\0', ' ', '\t', '\r', '\n');
        return value.Length == 0 ? null : value;
    }

    internal static IReadOnlyList<string> TokensFromConfig(string? json, CopilotAccount account)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
            if (Property(doc.RootElement, "authTokens") is not { ValueKind: JsonValueKind.Object } tokens) return [];
            var key = $"https://{account.Host}:{account.Login}";
            return new[] { key, key + ":github" }.Select(k => String(tokens, k)?.Trim())
                .Where(t => !string.IsNullOrEmpty(t)).Select(t => t!).Distinct(StringComparer.Ordinal).ToArray();
        }
        catch (JsonException) { return []; }
    }

    internal static IReadOnlyList<string> CredentialTargets(CopilotAccount account, IEnumerable<CopilotAccount> accounts) =>
        new[] { account.Id }.Concat(accounts.Where(a => string.Equals(a.Login, account.Login, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.Host, account.Host, StringComparison.OrdinalIgnoreCase)).Select(a => a.Id))
            .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Select(id => id + ".github-copilot-app").ToArray();

    internal static string EndpointFor(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || Uri.CheckHostName(host) != UriHostNameType.Dns || host.Contains(':') || host.EndsWith('.'))
            throw new ArgumentException("Invalid GitHub host", nameof(host));
        return $"https://api.{host}/copilot_internal/user";
    }

    internal static QuotaProvider? Parse(string json, CopilotAccount account, long nowMs)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var snapshots = Property(root, "quota_snapshots");
            if (snapshots.ValueKind != JsonValueKind.Object) return null;
            long? reset = DateTimeOffset.TryParseExact(String(root, "quota_reset_date"), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date.ToUnixTimeMilliseconds() : null;
            var limits = new List<QuotaLimit>();
            var extra = new List<string>();
            var found = false;
            foreach (var (key, label) in new[] { ("premium_interactions", "Requêtes premium"), ("chat", "Chat"), ("completions", "Completions") })
            {
                var quota = Property(snapshots, key);
                if (quota.ValueKind != JsonValueKind.Object) continue;
                var unlimited = Property(quota, "unlimited").ValueKind == JsonValueKind.True;
                var entitlement = Number(quota, "entitlement");
                var remaining = Number(quota, "percent_remaining");
                if (!unlimited && (entitlement is null || remaining is null)) continue;
                found = true;
                if (!unlimited && entitlement >= 0 && remaining is { } percent)
                {
                    var used = Math.Clamp(100 - percent, 0, 100);
                    limits.Add(new(label, used, reset, null, used >= 95 ? "critical" : used >= 80 ? "warning" : "normal"));
                }
                if (key != "premium_interactions") continue;
                if (Number(quota, "credits_used") is { } credits && entitlement is { } total)
                    extra.Add($"{credits.ToString(CultureInfo.InvariantCulture)} / {total.ToString(CultureInfo.InvariantCulture)}");
                if (Property(quota, "overage_permitted").ValueKind == JsonValueKind.True && Number(quota, "overage_count") is > 0 and var overage)
                    extra.Add($"dépassement : {overage.ToString(CultureInfo.InvariantCulture)}");
            }
            if (!found) return null;
            var plan = String(root, "copilot_plan")?.ToLowerInvariant() switch
            {
                "business" => "Business", "individual" => "Individual", "enterprise" => "Enterprise", "free" => "Free",
                "pro" => "Pro", "pro_plus" => "Pro+", _ => "GitHub Copilot"
            };
            return new("copilot", "GitHub Copilot", plan, limits, extra.Count > 0 ? string.Join(" · ", extra) : null, nowMs, null);
        }
        catch (JsonException) { return null; }
    }

    private static JsonElement Property(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;
    private static string? String(JsonElement obj, string name) => Property(obj, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static double? Number(JsonElement obj, string name) => Property(obj, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;

    private static string? ReadWindowsCredential(string target)
    {
        if (!CredReadW(target, 1, 0, out var ptr)) return null;
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(ptr);
            var bytes = new byte[credential.BlobSize];
            Marshal.Copy(credential.Blob, bytes, 0, bytes.Length);
            return DecodeCredentialBlob(bytes);
        }
        finally { CredFree(ptr); }
    }

    private static string? ReadMacCredential(string login)
    {
#if !WINDOWS
        return Sh.Run("security", "find-generic-password", "-s", "github-copilot", "-a", login, "-w");
#else
        return null;
#endif
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags, Type;
        public IntPtr TargetName, Comment;
        public long LastWritten;
        public uint BlobSize;
        public IntPtr Blob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes, TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string target, int type, int flags, out IntPtr credential);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr credential);
}
