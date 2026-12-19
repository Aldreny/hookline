using Hookline.Domain.Policies;

namespace Hookline.Domain.Tests;

public class BackoffPolicyTests
{
    private static readonly BackoffOptions Defaults = new();

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(4, 40)]
    [InlineData(5, 80)]
    [InlineData(6, 160)]
    [InlineData(7, 320)]
    [InlineData(8, 640)]
    [InlineData(9, 1280)]
    public void Delay_doubles_from_the_configured_base(int failedAttempt, int expectedSeconds)
    {
        var delay = BackoffPolicy.DelayFor(failedAttempt, Defaults);

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), delay);
    }

    [Fact]
    public void Delay_never_exceeds_the_cap()
    {
        var options = new BackoffOptions { BaseDelay = TimeSpan.FromMinutes(1), Multiplier = 3, MaxDelay = TimeSpan.FromMinutes(10) };

        var delay = BackoffPolicy.DelayFor(12, options);

        Assert.Equal(TimeSpan.FromMinutes(10), delay);
    }

    [Fact]
    public void Delay_rejects_attempt_zero()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => BackoffPolicy.DelayFor(0, Defaults));
    }

    [Fact]
    public void Jitter_stays_inside_the_configured_band()
    {
        var options = new BackoffOptions { BaseDelay = TimeSpan.FromSeconds(60), JitterRatio = 0.15 };

        for (var i = 0; i < 200; i++)
        {
            var jittered = BackoffPolicy.JitteredDelay(3, Guid.NewGuid(), options);

            Assert.InRange(jittered, TimeSpan.FromSeconds(240 * 0.85), TimeSpan.FromSeconds(240 * 1.15));
        }
    }

    [Fact]
    public void Jitter_is_deterministic_for_the_same_delivery()
    {
        var options = new BackoffOptions { BaseDelay = TimeSpan.FromSeconds(30), JitterRatio = 0.2 };
        var deliveryId = Guid.NewGuid();

        Assert.Equal(
            BackoffPolicy.JitteredDelay(2, deliveryId, options),
            BackoffPolicy.JitteredDelay(2, deliveryId, options));
    }

    [Fact]
    public void Jitter_is_spread_across_deliveries()
    {
        var options = new BackoffOptions { BaseDelay = TimeSpan.FromSeconds(30), JitterRatio = 0.2 };

        var distinct = Enumerable.Range(0, 50)
            .Select(_ => BackoffPolicy.JitteredDelay(2, Guid.NewGuid(), options))
            .Distinct()
            .Count();

        Assert.True(distinct > 20, $"expected a spread of delays, saw {distinct} distinct values");
    }

    [Fact]
    public void Zero_jitter_returns_the_nominal_delay()
    {
        var options = new BackoffOptions { BaseDelay = TimeSpan.FromSeconds(7), JitterRatio = 0 };

        Assert.Equal(TimeSpan.FromSeconds(7), BackoffPolicy.JitteredDelay(1, Guid.NewGuid(), options));
    }

    [Fact]
    public void Demo_schedule_is_short_enough_for_a_page_visit()
    {
        var demo = BackoffOptions.Demo;

        var total = Enumerable.Range(1, demo.MaxAttempts - 1)
            .Select(attempt => BackoffPolicy.DelayFor(attempt, demo))
            .Aggregate(TimeSpan.Zero, (sum, delay) => sum + delay);

        Assert.True(total < TimeSpan.FromSeconds(45), $"demo retries take {total}, too long for a visitor");
    }
}
