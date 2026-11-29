using TvLauncher.Diagnostics;

namespace TvLauncher.Tests;

public sealed class RateLimitTests
{
    [Fact]
    public void RateLimit_allows_20_a_second_then_counts_drops()
    {
        var limit = new RateLimit();
        var t = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

        var allowed = Enumerable.Range(0, 25).Count(i => limit.Allow(t.AddMilliseconds(i * 10)));

        Assert.Equal(20, allowed);
        Assert.Equal(5, limit.TakeDropped());
        Assert.Equal(0, limit.TakeDropped());
        Assert.True(limit.Allow(t.AddSeconds(1.1)));
    }
}
