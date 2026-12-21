using System.Text;
using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// FR-09 usage prediction: reads every task's transcript under ~/.workbuddy/projects/,
/// aggregates token usage by day, computes a linear trend, and predicts when the quota
/// will run out. Every test works on a temporary home so the real ~/.workbuddy is never
/// touched, and asserts that no prompt or path text reaches the result.
/// </summary>
public sealed class WorkBuddyUsagePredictionTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("phonebox-wb-predict-").FullName;
    private readonly Func<string> _clock;
    private const string Today = "2026-12-14";

    public WorkBuddyUsagePredictionTests()
    {
        _clock = WorkBuddyUsagePrediction.Day;
        WorkBuddyUsagePrediction.Day = () => Today;
    }

    public void Dispose()
    {
        WorkBuddyUsagePrediction.Day = _clock;
        ResetEnumerators();
        try { Directory.Delete(_home, recursive: true); } catch { }
    }

    private static void ResetEnumerators()
    {
        WorkBuddyUsagePrediction.EnumerateFilesInDir =
            dir => Directory.EnumerateFiles(dir, "*.jsonl", SearchOption.TopDirectoryOnly);
        WorkBuddyUsagePrediction.EnumerateSubDirs = dir => Directory.EnumerateDirectories(dir)
            .Where(sub => (new DirectoryInfo(sub).Attributes & FileAttributes.ReparsePoint) == 0);
    }

    /// <summary>Write a transcript under .workbuddy/projects/&lt;project&gt;/&lt;sid&gt;.jsonl.</summary>
    private string Write(string project, string sid, params string[] lines)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "projects", project)).FullName;
        var path = Path.Combine(dir, sid + ".jsonl");
        File.WriteAllLines(path, lines, Encoding.UTF8);
        return path;
    }

    private static long Ms(string day) =>
        DateTimeOffset.Parse(day + "T12:00:00").ToUnixTimeMilliseconds();

    private static string Turn(string model, long tokens, double credit, string day, string secret = "") =>
        JsonSerializer.Serialize(new
        {
            type = "message", role = "assistant", timestamp = Ms(day),
            providerData = new { model, rawUsage = new { total_tokens = tokens, credit } },
        })
        + (secret.Length > 0
            ? "\n" + JsonSerializer.Serialize(new { type = "message", role = "user", content = new[] { new { type = "text", text = secret } } })
            : "");

    private WorkBuddyUsagePrediction.Result Predict(bool enabled = true, long? quota = null) =>
        WorkBuddyUsagePrediction.Predict(enabled, _home, Today, quota);

    [Fact]
    public void AggregatesUsageAcrossProjectsByDay()
    {
        Write("proj-a", "11111111-1111-4111-8111-111111111111",
            Turn("glm", 1000, 1.5, "2026-12-14"),
            Turn("glm", 2000, 2.0, "2026-12-13"));
        Write("proj-b", "22222222-2222-4222-8222-222222222222",
            Turn("deepseek", 500, 0.5, "2026-12-14"));

        var r = Predict();
        Assert.True(r.Enabled);
        Assert.True(r.Available);
        Assert.NotNull(r.History);
        // newest first: 12-14 (1500 tokens) then 12-13 (2000)
        Assert.Equal("2026-12-14", r.History![0].Day);
        Assert.Equal(1500, r.History[0].Tokens);
        Assert.Equal("2026-12-13", r.History[1].Day);
        Assert.Equal(2000, r.History[1].Tokens);
        // daily average over the two days
        Assert.Equal(1750, r.DailyAverage, 6);
    }

    [Fact]
    public void SwitchOffNeverOpensTheTree()
    {
        Write("proj", "33333333-3333-4333-8333-333333333333",
            Turn("glm", 10, 0.1, "2026-12-14"));

        var r = Predict(enabled: false);
        Assert.False(r.Enabled);
        Assert.False(r.Available);
        Assert.Null(r.History);
    }

    [Fact]
    public void NoTranscriptsAnswerEmptyHistory()
    {
        var r = Predict();
        Assert.True(r.Enabled);
        Assert.True(r.Available);
        Assert.NotNull(r.History);
        Assert.Empty(r.History!);
        Assert.Equal(0, r.DailyAverage);
        Assert.Null(r.PredictedExhaustionDays);
    }

    [Fact]
    public void PredictsExhaustionFromDailyAverage()
    {
        // 10 days of 1000 tokens/day = 10000 total, quota 20000 → 10 more days
        var lines = Enumerable.Range(0, 10)
            .Select(i => Turn("glm", 1000, 1.0, $"2026-12-{5 + i:D2}")).ToArray();
        Write("proj", "44444444-4444-4444-8444-444444444444", lines);

        var r = Predict(quota: 20_000);
        Assert.NotNull(r.PredictedExhaustionDays);
        Assert.Equal(10, r.PredictedExhaustionDays);
        Assert.Null(r.Warning); // 10 days is past the 7-day warning threshold
    }

    [Fact]
    public void WarnsWhenExhaustionIsNear()
    {
        var lines = Enumerable.Range(0, 10)
            .Select(i => Turn("glm", 1000, 1.0, $"2026-12-{5 + i:D2}")).ToArray();
        Write("proj", "55555555-5555-4555-8555-555555555555", lines);

        // quota 12000 → 2000 left at 1000/day → 2 days
        var r = Predict(quota: 12_000);
        Assert.NotNull(r.PredictedExhaustionDays);
        Assert.Equal(2, r.PredictedExhaustionDays);
        Assert.NotNull(r.Warning);
        Assert.Contains("2 days", r.Warning);
    }

    [Fact]
    public void InsufficientDataDoesNotPredict()
    {
        // only 2 days of data, below MinDataDays = 3
        Write("proj", "66666666-6666-4666-8666-666666666666",
            Turn("glm", 1000, 1.0, "2026-12-13"),
            Turn("glm", 1000, 1.0, "2026-12-14"));

        var r = Predict(quota: 20_000);
        Assert.Null(r.PredictedExhaustionDays);
        Assert.Null(r.Warning);
    }

    [Fact]
    public void NoQuotaGivenSkipsPrediction()
    {
        Write("proj", "77777777-7777-4777-8777-777777777777",
            Turn("glm", 1000, 1.0, "2026-12-14"));

        var r = Predict(quota: null);
        Assert.Null(r.PredictedExhaustionDays);
        Assert.Null(r.Warning);
        Assert.NotNull(r.History);
    }

    [Fact]
    public void TrendIsPositiveWhenUsageGrows()
    {
        // usage grows by 100 tokens/day
        var lines = Enumerable.Range(0, 8)
            .Select(i => Turn("glm", 100 + i * 100, 0.1, $"2026-12-{7 + i:D2}")).ToArray();
        Write("proj", "88888888-8888-4888-8888-888888888888", lines);

        var r = Predict();
        Assert.True(r.Trend > 0, $"trend should be positive, was {r.Trend}");
    }

    [Fact]
    public void TrendIsNegativeWhenUsageDeclines()
    {
        var lines = Enumerable.Range(0, 8)
            .Select(i => Turn("glm", 800 - i * 100, 0.1, $"2026-12-{7 + i:D2}")).ToArray();
        Write("proj", "99999999-9999-4999-8999-999999999999", lines);

        var r = Predict();
        Assert.True(r.Trend < 0, $"trend should be negative, was {r.Trend}");
    }

    [Fact]
    public void PromptTextAndPathsNeverReachTheResult()
    {
        Write("proj", "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa",
            Turn("glm", 10, 0.1, "2026-12-14", secret: "C:\\Users\\yuanl\\secret-project token=abc123"));

        var r = Predict();
        Assert.Single(r.History!);
        Assert.Equal(10, r.History[0].Tokens);
        var json = JsonSerializer.Serialize(r);
        Assert.DoesNotContain("secret-project", json);
        Assert.DoesNotContain("yuanl", json);
        Assert.DoesNotContain("abc123", json);
    }

    [Fact]
    public void TornLinesAndBadJsonDoNotBreakTheRead()
    {
        Write("proj", "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb",
            "{this is not json",
            "[]",
            Turn("glm", 10, 0.1, "2026-12-14"),
            "{another torn line");

        var r = Predict();
        Assert.Single(r.History!);
        Assert.Equal(10, r.History[0].Tokens);
    }

    [Fact]
    public void AnUnreadableFolderDoesNotHideAnotherFoldersTranscript()
    {
        Write("proj-a", "cccccccc-cccc-4ccc-8ccc-cccccccccccc",
            Turn("glm", 10, 0.1, "2026-12-14"));
        var blocked = Directory.CreateDirectory(
            Path.Combine(_home, ".workbuddy", "projects", "blocked")).FullName;

        var realFiles = WorkBuddyUsagePrediction.EnumerateFilesInDir;
        var realSubs = WorkBuddyUsagePrediction.EnumerateSubDirs;
        try
        {
            WorkBuddyUsagePrediction.EnumerateFilesInDir = dir =>
                dir.Equals(blocked, StringComparison.OrdinalIgnoreCase)
                    ? throw new UnauthorizedAccessException("simulated")
                    : realFiles(dir);
            WorkBuddyUsagePrediction.EnumerateSubDirs = dir =>
                dir.Equals(blocked, StringComparison.OrdinalIgnoreCase)
                    ? throw new IOException("simulated")
                    : realSubs(dir);

            var r = Predict();
            Assert.Single(r.History!);
            Assert.Equal(10, r.History[0].Tokens);
        }
        finally
        {
            WorkBuddyUsagePrediction.EnumerateFilesInDir = realFiles;
            WorkBuddyUsagePrediction.EnumerateSubDirs = realSubs;
        }
    }

    [Fact]
    public void AReplayedUsageLineIsCountedAgain()
    {
        var line = Turn("glm", 10, 0.1, "2026-12-14");
        Write("proj", "dddddddd-dddd-4ddd-8ddd-dddddddddddd", line, line);

        var r = Predict();
        Assert.Equal(20, r.History![0].Tokens);
    }
}
