namespace PhoneBox.Agent;

public sealed partial class QuotaMonitor
{
    internal CopilotQuota Copilot { get; init; } = new();
    private sealed record CopilotReading(CopilotAccount? Account, QuotaProvider Provider);
    private volatile CopilotReading? _copilot;
    private volatile CopilotAccount? _copilotIdentity;
    private long _nextCopilot;
    private int _copilotFailures;
    private bool _copilotLoaded;

    private void LoadCopilotCache()
    {
        if (_copilotLoaded) return;
        _copilotLoaded = true;
        if (Copilot.LoadCache() is { } cached)
        {
            _copilot ??= new(cached.Account, cached.Provider);
            _copilotIdentity = cached.Account;
        }
    }

    private QuotaProvider? CopilotSnapshot(QuotaProvider? external, long now)
    {
        var reading = _copilot;
        return reading?.Account is not null && _copilotIdentity is { } identity && CopilotQuota.SameAccount(reading.Account, identity)
            ? GrokSelect(reading.Provider, external, now) : null;
    }

    internal async Task CopilotTickAsync(long nowMs, CancellationToken ct)
    {
        if (config?.Get().ShowCopilotQuota() != true) return;
        LoadCopilotCache();
        if (_nextCopilot - nowMs > 900_000) _nextCopilot = nowMs + 900_000;
        if (nowMs < _nextCopilot) return;
        // Set a deadline before awaiting so unexpected failures cannot cause a tight retry loop.
        _nextCopilot = nowMs + (long)CopilotDelay(false, ++_copilotFailures, null).TotalMilliseconds;
        var started = Environment.TickCount64;
        _copilotIdentity = null;
        var reading = await Copilot.TickAsync(nowMs, ct, scheduled: false);
        var ok = reading is { Error: null };
        if (ok)
        {
            _copilotFailures = 0;
            _copilot = new(Copilot.Account, reading!);
        }
        else if (reading?.Error == "Reconnectez GitHub Copilot")
            _copilot = new(Copilot.Account, reading with { Limits = [], Extra = null });
        else if (reading is { UpdatedAt: not null })
            _copilot = new(Copilot.Account, reading with { Error = null });
        else if (reading is not null)
            _copilot = new(Copilot.Account, reading);
        _copilotIdentity = Copilot.Account;
        var elapsed = Copilot.LastRetryAfter is null ? 0 : Math.Max(0, Environment.TickCount64 - started);
        _nextCopilot = nowMs + elapsed + (long)CopilotDelay(ok, _copilotFailures, Copilot.LastRetryAfter).TotalMilliseconds;
    }

    internal static TimeSpan CopilotDelay(bool ok, int failures, TimeSpan? retryAfter)
    {
        var delay = ClaudeDelay(ok, failures, retryAfter);
        return delay > TimeSpan.FromMinutes(15) ? TimeSpan.FromMinutes(15) : delay;
    }

    internal static TimeSpan? RetryAfter(HttpResponseMessage? response) => RetryAfter(response?.Headers.RetryAfter);
}
