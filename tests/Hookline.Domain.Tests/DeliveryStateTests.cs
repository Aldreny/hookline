using Hookline.Domain.Common;
using Hookline.Domain.Entities;
using Hookline.Domain.Enums;
using Hookline.Domain.Policies;

namespace Hookline.Domain.Tests;

public class DeliveryStateTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void New_delivery_is_due_immediately_with_the_endpoint_attempt_budget()
    {
        var delivery = Delivery.Create(Guid.NewGuid(), Guid.NewGuid(), 5, Now);

        Assert.Equal(DeliveryStatus.Pending, delivery.Status);
        Assert.Equal(0, delivery.AttemptCount);
        Assert.Equal(5, delivery.MaxAttempts);
        Assert.Equal(5, delivery.AttemptCeiling);
        Assert.Equal(Now, delivery.NextAttemptAt);
    }

    [Fact]
    public void Success_clears_the_lease_and_stores_the_status_code()
    {
        var delivery = Delivery.Create(Guid.NewGuid(), Guid.NewGuid(), 3, Now);
        delivery.AttemptCount = 1;
        delivery.LeaseOwner = "worker-1";
        delivery.LeaseExpiresAt = Now.AddMinutes(2);

        delivery.RecordSuccess(Now.AddSeconds(1), 200);

        Assert.Equal(DeliveryStatus.Succeeded, delivery.Status);
        Assert.Equal(200, delivery.LastStatusCode);
        Assert.Null(delivery.LeaseOwner);
        Assert.Null(delivery.LeaseExpiresAt);
        Assert.Equal(Now.AddSeconds(1), delivery.CompletedAt);
    }

    [Fact]
    public void Failure_before_the_last_attempt_schedules_the_next_one()
    {
        var delivery = Delivery.Create(Guid.NewGuid(), Guid.NewGuid(), 3, Now);
        delivery.AttemptCount = 1;

        var next = Now.AddSeconds(5);
        delivery.RecordFailure(Now, "HTTP 500", 500, next);

        Assert.Equal(DeliveryStatus.Pending, delivery.Status);
        Assert.Equal(next, delivery.NextAttemptAt);
        Assert.Equal(500, delivery.LastStatusCode);
        Assert.Null(delivery.CompletedAt);
    }

    [Fact]
    public void Failure_on_the_last_attempt_dead_letters_the_delivery()
    {
        var delivery = Delivery.Create(Guid.NewGuid(), Guid.NewGuid(), 3, Now);
        delivery.AttemptCount = 3;

        delivery.RecordFailure(Now, "HTTP 500", 500, Now.AddSeconds(60));

        Assert.Equal(DeliveryStatus.DeadLettered, delivery.Status);
        Assert.Equal(Now, delivery.CompletedAt);
    }

    [Fact]
    public void Replay_moves_the_ceiling_forward_so_attempt_numbers_stay_unique()
    {
        var delivery = Delivery.Create(Guid.NewGuid(), Guid.NewGuid(), 3, Now);
        delivery.AttemptCount = 3;
        delivery.RecordFailure(Now, "HTTP 500", 500, Now);

        delivery.Replay(Now.AddMinutes(1));

        Assert.Equal(DeliveryStatus.Pending, delivery.Status);
        Assert.Equal(3, delivery.AttemptCount);
        Assert.Equal(6, delivery.AttemptCeiling);
        Assert.Equal(1, delivery.ReplayCount);
        Assert.Null(delivery.CompletedAt);
        Assert.Equal(Now.AddMinutes(1), delivery.NextAttemptAt);
    }

    [Fact]
    public void Replay_refuses_a_delivery_that_is_not_dead_lettered()
    {
        var delivery = Delivery.Create(Guid.NewGuid(), Guid.NewGuid(), 3, Now);

        Assert.Throws<ConflictException>(() => delivery.Replay(Now));
    }

    [Fact]
    public void Abandon_dead_letters_with_a_reason()
    {
        var delivery = Delivery.Create(Guid.NewGuid(), Guid.NewGuid(), 3, Now);

        delivery.Abandon(Now, "endpoint is inactive");

        Assert.Equal(DeliveryStatus.DeadLettered, delivery.Status);
        Assert.Equal("endpoint is inactive", delivery.LastError);
    }

    [Fact]
    public void Next_attempt_uses_the_backoff_policy_for_this_delivery()
    {
        var delivery = Delivery.Create(Guid.NewGuid(), Guid.NewGuid(), 5, Now);
        var options = new BackoffOptions { BaseDelay = TimeSpan.FromSeconds(10), Multiplier = 2, JitterRatio = 0 };

        var next = delivery.ComputeNextAttempt(3, options, Now);

        Assert.Equal(Now.AddSeconds(40), next);
    }
}
