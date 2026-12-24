using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

public class LocalZoneTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromMinutes(-210), "test", "test", "test summer",
        [TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 4, 1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 10, 1))]);

    [Theory]
    [InlineData("2026-01-15T12:00:00Z", -210)] // half hours count
    [InlineData("2026-07-15T12:00:00Z", -150)] // and so does summer time
    public void TheOffsetIsTheOneOfThatMoment(string at, int minutes) =>
        Assert.Equal(minutes, LocalZone.OffsetMinutes(Zone, DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void ThisComputersOffsetIsAPlausibleOne() => Assert.InRange(LocalZone.OffsetMinutes(), -14 * 60, 14 * 60);
}
