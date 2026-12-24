namespace PhoneBox.Agent;

/// <summary>This computer's time zone as it is now: .NET keeps the one from the start until it is told to look again.</summary>
internal static class LocalZone
{
    private const long LookAgainMs = 60_000;
    private static long _looked = -LookAgainMs;

    /// <summary>Minutes this computer's clock is ahead of UTC, daylight saving time included.</summary>
    internal static int OffsetMinutes()
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _looked) >= LookAgainMs)
        {
            Interlocked.Exchange(ref _looked, now);
            TimeZoneInfo.ClearCachedData();
        }
        return OffsetMinutes(TimeZoneInfo.Local, DateTimeOffset.UtcNow);
    }

    internal static int OffsetMinutes(TimeZoneInfo zone, DateTimeOffset at) => (int)Math.Round(zone.GetUtcOffset(at).TotalMinutes);
}
