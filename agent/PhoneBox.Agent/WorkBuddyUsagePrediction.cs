using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// FR-09: usage prediction for WorkBuddy AI quotas. Reads every task's transcript
/// under ~/.workbuddy/projects/, aggregates token usage by day, computes a linear
/// trend, and predicts when the quota will run out. All data is read-only and
/// aggregated — no per-task or per-chat details leave the computer.
/// Off by default, gated by <see cref="WorkBuddyConfig.UsagePrediction"/>.
/// </summary>
public static class WorkBuddyUsagePrediction
{
    // Only the last N days feed the trend, so a burst from months ago does not
    // flatten a recent spike. 30 days = a reasonable billing window.
    internal const int TrendWindowDays = 30;
    // At least this many days of data are needed before a prediction is offered.
    internal const int MinDataDays = 3;
    // A prediction closer than this many days away triggers a warning.
    internal const int WarningThresholdDays = 7;

    /// <summary>One day's aggregated usage.</summary>
    /// <param name="Day">yyyy-MM-dd</param>
    /// <param name="Tokens">Total tokens consumed that day.</param>
    /// <param name="Credit">Total credit consumed that day.</param>
    /// <param name="Calls">Total assistant turns that day.</param>
    public sealed record DailyUsage(string Day, long Tokens, double Credit, long Calls);

    /// <summary>The prediction result.</summary>
    /// <param name="Enabled">The usage prediction switch.</param>
    /// <param name="Available">Data could be read.</param>
    /// <param name="History">Daily usage for the trend window, newest first.</param>
    /// <param name="DailyAverage">Average daily token consumption.</param>
    /// <param name="Trend">Linear trend slope (tokens/day). Positive = increasing.</param>
    /// <param name="PredictedExhaustionDays">Estimated days until quota exhaustion, or null when data is insufficient or usage is flat/declining.</param>
    /// <param name="Warning">A warning text when exhaustion is near, or null.</param>
    public sealed record Result(bool Enabled, bool Available,
        IReadOnlyList<DailyUsage>? History,
        double DailyAverage, double Trend,
        long? PredictedExhaustionDays, string? Warning)
    {
        internal static readonly Result Disabled = new(false, false, null, 0, 0, null, null);
        internal static readonly Result Unavailable = new(true, false, null, 0, 0, null, null);
    }

    // Test-only seams for the directory walk.
    internal static Func<string, IEnumerable<string>> EnumerateFilesInDir { get; set; } =
        dir => Directory.EnumerateFiles(dir, "*.jsonl", SearchOption.TopDirectoryOnly);
    internal static Func<string, IEnumerable<string>> EnumerateSubDirs { get; set; } =
        dir => Directory.EnumerateDirectories(dir)
            .Where(sub => (new DirectoryInfo(sub).Attributes & FileAttributes.ReparsePoint) == 0);

    internal static Func<string> Day { get; set; } = LocalDay;
    internal static string LocalDay() => DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Compute the usage prediction. <paramref name="totalQuotaTokens"/> is the
    /// total quota available (e.g. 1_000_000 for a 1M token plan); pass null to
    /// skip the exhaustion prediction and return only the trend.
    /// </summary>
    public static Result Predict(bool enabled, string? homeDir = null, string? day = null,
        long? totalQuotaTokens = null, WorkBuddyEdition? edition = null)
    {
        edition ??= WorkBuddyEdition.Cn;
        if (!enabled) return Result.Disabled;
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0) return Result.Unavailable;
        var today = day ?? Day();

        // Walk the projects tree and aggregate by day.
        var root = Path.Combine(home, edition.Folder, "projects");
        if (!Directory.Exists(root)) return new Result(true, true, [], 0, 0, null, null);

        var daily = new Dictionary<string, DailyAcc>(StringComparer.Ordinal);
        WalkProjects(root, daily, today);

        if (daily.Count == 0) return new Result(true, true, [], 0, 0, null, null);

        // Build the history list, newest first, capped to the trend window.
        var sorted = daily.OrderByDescending(kv => kv.Key).ToList();
        var window = sorted.Take(TrendWindowDays).ToList();
        var history = window.Select(kv => new DailyUsage(kv.Key, kv.Value.Tokens, kv.Value.Credit, kv.Value.Calls)).ToList();

        // Compute daily average over the window.
        var totalTokens = window.Sum(kv => kv.Value.Tokens);
        var days = window.Count;
        var dailyAvg = days > 0 ? (double)totalTokens / days : 0d;

        // Linear regression: y = a + bx, where x = day index (0 = oldest in window).
        var trend = ComputeTrend(window);

        // Predict exhaustion.
        long? exhaustionDays = null;
        string? warning = null;
        if (totalQuotaTokens.HasValue && dailyAvg > 0 && days >= MinDataDays)
        {
            // Use the trend-adjusted daily rate: if the trend is positive, the
            // rate is dailyAvg + trend * (window/2); if negative, just dailyAvg.
            var rate = trend > 0 ? dailyAvg + trend * (days / 2.0) : dailyAvg;
            if (rate > 0)
            {
                // Estimate how many tokens have been used so far this period.
                // We don't know the period start, so we use the total from the
                // window as a proxy for recent consumption.
                var remaining = totalQuotaTokens.Value - totalTokens;
                if (remaining > 0)
                {
                    exhaustionDays = (long)Math.Ceiling(remaining / rate);
                    if (exhaustionDays <= WarningThresholdDays)
                        warning = $"At the current rate, the quota will run out in about {exhaustionDays} day{(exhaustionDays == 1 ? "" : "s")}.";
                }
                else
                {
                    warning = "The quota may already be exhausted based on recent usage.";
                }
            }
        }

        return new Result(true, true, history, dailyAvg, trend, exhaustionDays, warning);
    }

    /// <summary>Walk every project folder and aggregate usage by day.</summary>
    private static void WalkProjects(string root, Dictionary<string, DailyAcc> daily, string today)
    {
        try
        {
            foreach (var sub in EnumerateSubDirs(root))
                WalkTranscripts(sub, daily, today);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void WalkTranscripts(string dir, Dictionary<string, DailyAcc> daily, string today)
    {
        try
        {
            foreach (var file in EnumerateFilesInDir(dir))
                AggregateFile(file, daily, today);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        try
        {
            foreach (var sub in EnumerateSubDirs(dir))
                WalkTranscripts(sub, daily, today);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void AggregateFile(string path, Dictionary<string, DailyAcc> daily, string today)
    {
        FileInfo info;
        try { info = new FileInfo(path); }
        catch { return; }
        // Skip files larger than 256 MB, the same cap WorkBuddyTaskUsage uses.
        if (!info.Exists || info.Length > 256 * 1024 * 1024) return;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.Length == 0) continue;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); }
                catch (JsonException) { continue; }
                using (doc)
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    if (!root.TryGetProperty("providerData", out var pd) || pd.ValueKind != JsonValueKind.Object) continue;
                    if (!pd.TryGetProperty("rawUsage", out var raw) || raw.ValueKind != JsonValueKind.Object) continue;

                    var tokens = Count(raw, "total_tokens");
                    var credit = Number(raw, "credit");
                    if (tokens <= 0 && credit <= 0) continue;

                    var day = DayOf(root, today);
                    if (!daily.TryGetValue(day, out var acc)) daily[day] = acc = new DailyAcc();
                    acc.Add(tokens, credit);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Simple linear regression over daily totals. Returns the slope (tokens/day).</summary>
    internal static double ComputeTrend(IReadOnlyList<KeyValuePair<string, DailyAcc>> window)
    {
        if (window.Count < 2) return 0;
        var n = window.Count;
        // x = 0 for the oldest day, n-1 for the newest.
        double sumX = 0, sumY = 0, sumXy = 0, sumXx = 0;
        for (var i = 0; i < n; i++)
        {
            var x = (double)i;
            var y = (double)window[n - 1 - i].Value.Tokens; // oldest first in x
            sumX += x;
            sumY += y;
            sumXy += x * y;
            sumXx += x * x;
        }
        var slope = (n * sumXy - sumX * sumY) / (n * sumXx - sumX * sumX);
        return double.IsFinite(slope) ? slope : 0;
    }

    /// <summary>The turn's own local date, same heuristic as WorkBuddyTaskUsage.DayOf.</summary>
    private static string DayOf(JsonElement root, string today)
    {
        if (!root.TryGetProperty("timestamp", out var ts) || ts.ValueKind != JsonValueKind.Number
            || !ts.TryGetInt64(out var raw) || raw <= 0) return today;
        var ms = raw < 100_000_000_000L ? raw * 1000 : raw;
        try
        {
            var dt = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
            return dt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException) { return today; }
    }

    internal sealed class DailyAcc
    {
        public long Tokens;
        public double Credit;
        public long Calls;
        public void Add(long tokens, double credit)
        {
            Tokens = Tokens > long.MaxValue - tokens ? long.MaxValue : Tokens + tokens;
            Credit += credit;
            Calls++;
        }
    }

    private static long Count(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) && n >= 0 ? n : 0;

    private static double Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) && d >= 0 ? d : 0d;
}
