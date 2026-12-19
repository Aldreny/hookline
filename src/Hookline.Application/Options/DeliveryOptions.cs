using Hookline.Domain.Policies;

namespace Hookline.Application.Options;

/// <summary>
/// Everything about delivery behaviour that an operator might want to tune, bound from
/// configuration so the published retry table can be changed without a code change.
/// </summary>
public sealed class DeliveryOptions
{
    public const string SectionName = "Delivery";

    /// <summary>Retry schedule and attempt budget.</summary>
    public BackoffOptions Backoff { get; set; } = new();

    /// <summary>How long a worker owns a claimed delivery before another worker may take it back.</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Deliveries claimed per dispatch cycle.</summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>Idle wait between dispatch cycles.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How long the dispatcher stays quiet for a graceful shutdown.</summary>
    public TimeSpan ShutdownGrace { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Default attempts for a new endpoint.</summary>
    public int DefaultMaxAttempts { get; set; } = 10;

    /// <summary>How long a rotated secret keeps signing.</summary>
    public TimeSpan RotationWindow { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Characters of a subscriber response kept in the attempt log.</summary>
    public int ResponseSnippetLength { get; set; } = 512;

    /// <summary>Per-attempt HTTP timeout.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Receiver-side clock skew tolerated by the documented verification recipe.</summary>
    public TimeSpan SignatureTolerance { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>Hosted dispatcher switches, mostly so integration tests can drive dispatch by hand.</summary>
public sealed class DispatcherOptions
{
    public const string SectionName = "Dispatcher";

    public bool Enabled { get; set; } = true;
}

/// <summary>Settings for the public demo page and the in-app sink it delivers to.</summary>
public sealed class DemoOptions
{
    public const string SectionName = "Demo";

    public bool Enabled { get; set; } = true;

    /// <summary>Fire one sample event at startup so a first-time visitor sees a finished delivery.</summary>
    public bool SeedSampleOnStartup { get; set; } = true;

    /// <summary>Attempts the flaky demo sink fails before it starts accepting.</summary>
    public int FlakyFailures { get; set; } = 2;

    /// <summary>Attempts the broken demo sink fails, so the delivery reaches dead letter.</summary>
    public int BrokenFailures { get; set; } = 4;

    /// <summary>Maximum demo events a single visitor can fire per minute.</summary>
    public int FiresPerMinute { get; set; } = 12;
}
