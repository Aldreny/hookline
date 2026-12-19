using Hookline.Domain.Common;
using Hookline.Domain.Enums;

namespace Hookline.Domain.Entities;

/// <summary>
/// One HTTP attempt against a subscriber, kept forever so an operator can answer
/// "what exactly did they return at 03:12" without re-running anything.
/// </summary>
public class DeliveryAttempt : Entity
{
    public Guid DeliveryId { get; set; }

    public int AttemptNumber { get; set; }

    public DateTime StartedAt { get; set; }

    public DateTime CompletedAt { get; set; }

    public int? StatusCode { get; set; }

    public long LatencyMs { get; set; }

    /// <summary>First part of the response body, trimmed for storage.</summary>
    public string? ResponseSnippet { get; set; }

    public string? Error { get; set; }

    public AttemptOutcome Outcome { get; set; }

    /// <summary>Unix timestamp that was signed and sent, so a replay can be reasoned about later.</summary>
    public long SignatureTimestamp { get; set; }

    public string? LeaseOwner { get; set; }
}
