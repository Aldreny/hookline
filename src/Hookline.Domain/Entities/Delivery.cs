using Hookline.Domain.Common;
using Hookline.Domain.Enums;
using Hookline.Domain.Policies;

namespace Hookline.Domain.Entities;

/// <summary>
/// One event on its way to one endpoint. The entity owns the state machine: a delivery is
/// claimed (InFlight) by a worker, then either succeeds or goes back to Pending with the next
/// attempt time already computed, and after the last allowed attempt it is dead lettered.
/// </summary>
public class Delivery : Entity
{
    public Guid EventId { get; set; }

    public Guid EndpointId { get; set; }

    public DeliveryStatus Status { get; set; } = DeliveryStatus.Pending;

    /// <summary>Attempts started so far. Incremented by the claim, not by the result.</summary>
    public int AttemptCount { get; set; }

    public int MaxAttempts { get; set; } = 10;

    /// <summary>
    /// Attempt number at which the current attempt series is exhausted. It equals MaxAttempts on a
    /// fresh delivery and moves forward by MaxAttempts on every replay, which keeps attempt numbers
    /// unique for the whole life of the delivery (the attempt log is append only).
    /// </summary>
    public int AttemptCeiling { get; set; } = 10;

    public DateTime NextAttemptAt { get; set; }

    public string? LeaseOwner { get; set; }

    public DateTime? LeaseExpiresAt { get; set; }

    public int? LastStatusCode { get; set; }

    public string? LastError { get; set; }

    public DateTime? CompletedAt { get; set; }

    /// <summary>How many times an operator has replayed this delivery.</summary>
    public int ReplayCount { get; set; }

    public WebhookEvent? Event { get; set; }

    public WebhookEndpoint? Endpoint { get; set; }

    public List<DeliveryAttempt> Attempts { get; set; } = new();

    public static Delivery Create(Guid eventId, Guid endpointId, int maxAttempts, DateTime now)
    {
        return new Delivery
        {
            EventId = eventId,
            EndpointId = endpointId,
            Status = DeliveryStatus.Pending,
            AttemptCount = 0,
            MaxAttempts = maxAttempts,
            AttemptCeiling = maxAttempts,
            NextAttemptAt = now,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public void RecordSuccess(DateTime now, int? statusCode = null)
    {
        Status = DeliveryStatus.Succeeded;
        LastStatusCode = statusCode ?? LastStatusCode;
        CompletedAt = now;
        LeaseOwner = null;
        LeaseExpiresAt = null;
        LastError = null;
        Touch(now);
    }

    /// <summary>
    /// Records a failed attempt. <paramref name="nextAttemptAt"/> is only used while attempts remain;
    /// on the last one the delivery moves to DeadLettered and the operator decides what happens next.
    /// </summary>
    public void RecordFailure(DateTime now, string error, int? statusCode, DateTime nextAttemptAt)
    {
        LastError = error;
        LastStatusCode = statusCode;
        LeaseOwner = null;
        LeaseExpiresAt = null;
        Touch(now);

        if (AttemptCount >= AttemptCeiling)
        {
            Status = DeliveryStatus.DeadLettered;
            CompletedAt = now;
            return;
        }

        Status = DeliveryStatus.Pending;
        NextAttemptAt = nextAttemptAt;
    }

    /// <summary>
    /// Puts a dead lettered delivery back in the queue with a fresh attempt budget.
    /// Only dead letters can be replayed: replaying a live delivery would duplicate sends.
    /// </summary>
    public void Replay(DateTime now)
    {
        if (Status != DeliveryStatus.DeadLettered)
        {
            throw new ConflictException($"Only dead lettered deliveries can be replayed (current status: {Status}).");
        }

        Status = DeliveryStatus.Pending;
        AttemptCeiling = AttemptCount + MaxAttempts;
        NextAttemptAt = now;
        CompletedAt = null;
        LastError = null;
        LastStatusCode = null;
        ReplayCount++;
        Touch(now);
    }

    /// <summary>
    /// Stops a delivery for a reason that retrying cannot fix (endpoint deactivated, secret
    /// unreadable). It lands in the dead letter queue so it is visible and replayable.
    /// </summary>
    public void Abandon(DateTime now, string reason)
    {
        Status = DeliveryStatus.DeadLettered;
        LastError = reason;
        CompletedAt = now;
        LeaseOwner = null;
        LeaseExpiresAt = null;
        Touch(now);
    }

    public DateTime ComputeNextAttempt(int failedAttempt, BackoffOptions options, DateTime now) =>
        now.Add(BackoffPolicy.JitteredDelay(failedAttempt, Id, options));
}
