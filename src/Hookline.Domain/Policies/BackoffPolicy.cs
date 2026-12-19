namespace Hookline.Domain.Policies;

/// <summary>
/// Retry timing is a business rule, not a scheduling detail, so it lives in the domain
/// and is a pure function of the attempt number. That makes the published schedule
/// (see the README table) exactly what the code computes, and it is trivial to test.
/// </summary>
public sealed record BackoffOptions
{
    /// <summary>Delay after the first failed attempt.</summary>
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Growth factor between attempts.</summary>
    public double Multiplier { get; init; } = 2.0;

    /// <summary>Hard ceiling on a single delay.</summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromHours(6);

    /// <summary>
    /// Spread applied around the computed delay so a batch of deliveries that failed
    /// together does not come back as one thundering herd. 0 disables jitter.
    /// </summary>
    public double JitterRatio { get; init; } = 0.15;

    /// <summary>Total attempts before a delivery is dead lettered.</summary>
    public int MaxAttempts { get; init; } = 10;

    /// <summary>Compressed schedule used by the public demo so a visitor sees a full retry story in seconds.</summary>
    public static BackoffOptions Demo { get; } = new()
    {
        BaseDelay = TimeSpan.FromSeconds(2),
        Multiplier = 2.0,
        MaxDelay = TimeSpan.FromSeconds(30),
        JitterRatio = 0,
        MaxAttempts = 4
    };
}

public static class BackoffPolicy
{
    /// <summary>
    /// Nominal delay before the next attempt, given how many attempts have already failed
    /// (1 means the first attempt just failed).
    /// </summary>
    public static TimeSpan DelayFor(int failedAttempt, BackoffOptions options)
    {
        if (failedAttempt < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(failedAttempt), "Attempt numbers start at 1.");
        }

        var exponent = Math.Min(failedAttempt - 1, 32);
        var ticks = options.BaseDelay.Ticks * Math.Pow(options.Multiplier, exponent);

        if (double.IsNaN(ticks) || ticks >= options.MaxDelay.Ticks)
        {
            return options.MaxDelay;
        }

        return TimeSpan.FromTicks((long)ticks);
    }

    /// <summary>
    /// The delay actually stored on the delivery: <see cref="DelayFor"/> with a deterministic
    /// spread derived from the delivery id, so the same delivery always gets the same jitter
    /// and a test can assert the bounds instead of hoping.
    /// </summary>
    public static TimeSpan JitteredDelay(int failedAttempt, Guid deliveryId, BackoffOptions options)
    {
        var nominal = DelayFor(failedAttempt, options);

        if (options.JitterRatio <= 0)
        {
            return nominal;
        }

        var fraction = DeterministicFraction(deliveryId, failedAttempt);
        var factor = 1.0 + ((fraction * 2.0) - 1.0) * options.JitterRatio;
        var jittered = TimeSpan.FromTicks((long)(nominal.Ticks * factor));

        return jittered < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : jittered;
    }

    private static double DeterministicFraction(Guid deliveryId, int failedAttempt)
    {
        Span<byte> buffer = stackalloc byte[20];
        deliveryId.TryWriteBytes(buffer);
        BitConverter.TryWriteBytes(buffer[16..], failedAttempt);

        Span<byte> hash = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(buffer, hash);

        var value = BitConverter.ToUInt32(hash[..4]);
        return value / (double)uint.MaxValue;
    }
}
