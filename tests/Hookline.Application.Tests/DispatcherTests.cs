using Hookline.Application.Abstractions;
using Hookline.Application.Contracts;
using Hookline.Application.Deliveries;
using Hookline.Application.Endpoints;
using Hookline.Application.Events;
using Hookline.Domain.Enums;
using Hookline.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hookline.Application.Tests;

public class DispatcherTests
{
    private const string Payload = "{\"orderId\":\"A-1\"}";

    private static async Task<(Guid EventId, Guid DeliveryId)> SeedAsync(TestApp app, int maxAttempts = 3)
    {
        await using var scope = app.CreateScope();
        var endpoints = scope.ServiceProvider.GetRequiredService<EndpointService>();
        var (endpoint, _) = await endpoints.CreateAsync(new CreateEndpointRequest("Shop", "https://shop.example/hook", "*", maxAttempts), default);

        var ingest = scope.ServiceProvider.GetRequiredService<IngestEventService>();
        var outcome = await ingest.IngestAsync(new IngestEventCommand("order.paid", Payload, $"key-{Guid.NewGuid():N}"), default);

        return (outcome.Event.Id, outcome.Deliveries.Single(d => d.EndpointId == endpoint.Id).Id);
    }

    [Fact]
    public async Task A_successful_delivery_is_recorded_with_its_attempt()
    {
        await using var app = new TestApp();
        var (_, deliveryId) = await SeedAsync(app);

        await using (var scope = app.CreateScope())
        {
            var processed = await scope.ServiceProvider.GetRequiredService<DeliveryDispatcher>().DispatchOnceAsync(default);
            Assert.Equal(1, processed);
        }

        await using (var scope = app.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();
            var delivery = await db.Deliveries.Include(d => d.Attempts).SingleAsync(d => d.Id == deliveryId);

            Assert.Equal(DeliveryStatus.Succeeded, delivery.Status);
            Assert.Equal(1, delivery.AttemptCount);
            Assert.Single(delivery.Attempts);
            Assert.Equal(200, delivery.Attempts[0].StatusCode);
            Assert.Equal(AttemptOutcome.Succeeded, delivery.Attempts[0].Outcome);
            Assert.Equal(1, delivery.Attempts[0].AttemptNumber);
        }

        Assert.Single(app.Transport.Requests);
    }

    [Fact]
    public async Task A_failed_attempt_schedules_the_next_one_on_the_backoff_curve()
    {
        await using var app = new TestApp();
        var (_, deliveryId) = await SeedAsync(app);
        app.Transport.Handler = _ => new TransportResult(AttemptOutcome.HttpError, 503, 25, "busy", "HTTP 503");

        await using (var scope = app.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DeliveryDispatcher>().DispatchOnceAsync(default);
        }

        await using (var scope = app.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();
            var delivery = await db.Deliveries.Include(d => d.Attempts).SingleAsync(d => d.Id == deliveryId);

            Assert.Equal(DeliveryStatus.Pending, delivery.Status);
            Assert.Equal(1, delivery.AttemptCount);
            Assert.Equal(503, delivery.LastStatusCode);
            Assert.Equal(app.Clock.UtcNow.AddSeconds(10), delivery.NextAttemptAt);
            Assert.Single(delivery.Attempts);
            Assert.Equal("busy", delivery.Attempts[0].ResponseSnippet);
        }
    }

    [Fact]
    public async Task The_same_delivery_is_not_claimed_again_before_it_is_due()
    {
        await using var app = new TestApp();
        await SeedAsync(app);
        app.Transport.Handler = _ => new TransportResult(AttemptOutcome.HttpError, 500, 5, null, "HTTP 500");

        await using (var scope = app.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DeliveryDispatcher>().DispatchOnceAsync(default);
        }

        await using (var scope = app.CreateScope())
        {
            var second = await scope.ServiceProvider.GetRequiredService<DeliveryDispatcher>().DispatchOnceAsync(default);
            Assert.Equal(0, second);
        }

        Assert.Single(app.Transport.Requests);
    }

    [Fact]
    public async Task A_delivery_dead_letters_when_the_budget_is_spent_and_replay_puts_it_back()
    {
        await using var app = new TestApp();
        var (_, deliveryId) = await SeedAsync(app, maxAttempts: 2);
        app.Transport.Handler = _ => new TransportResult(AttemptOutcome.HttpError, 500, 5, null, "HTTP 500");

        for (var i = 0; i < 2; i++)
        {
            await using var scope = app.CreateScope();
            await scope.ServiceProvider.GetRequiredService<DeliveryDispatcher>().DispatchOnceAsync(default);
            app.Clock.UtcNow = app.Clock.UtcNow.AddMinutes(5);
        }

        await using (var scope = app.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();
            var delivery = await db.Deliveries.Include(d => d.Attempts).SingleAsync(d => d.Id == deliveryId);
            Assert.Equal(DeliveryStatus.DeadLettered, delivery.Status);
            Assert.Equal(2, delivery.Attempts.Count);
        }

        app.Transport.Handler = _ => new TransportResult(AttemptOutcome.Succeeded, 200, 4, "ok", null);

        await using (var scope = app.CreateScope())
        {
            var replay = scope.ServiceProvider.GetRequiredService<ReplayService>();
            var dto = await replay.ReplayDeliveryAsync(deliveryId, default);
            Assert.Equal("Pending", dto.Status);
            Assert.Equal(1, dto.ReplayCount);
        }

        await using (var scope = app.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DeliveryDispatcher>().DispatchOnceAsync(default);
        }

        await using (var scope = app.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();
            var delivery = await db.Deliveries.Include(d => d.Attempts).SingleAsync(d => d.Id == deliveryId);

            Assert.Equal(DeliveryStatus.Succeeded, delivery.Status);
            Assert.Equal(3, delivery.AttemptCount); // attempt numbers continue after the replay
            Assert.Equal(3, delivery.Attempts.Count);
            Assert.Equal(4, delivery.AttemptCeiling); // replay granted a fresh budget of 2 from attempt 2
        }
    }

    [Fact]
    public async Task Replaying_a_live_delivery_is_a_conflict()
    {
        await using var app = new TestApp();
        var (_, deliveryId) = await SeedAsync(app);

        await using var scope = app.CreateScope();
        var replay = scope.ServiceProvider.GetRequiredService<ReplayService>();

        await Assert.ThrowsAsync<Hookline.Domain.Common.ConflictException>(() => replay.ReplayDeliveryAsync(deliveryId, default));
    }

    [Fact]
    public async Task Replaying_an_event_replays_every_dead_letter_it_owns()
    {
        await using var app = new TestApp();
        Guid eventId;

        await using (var scope = app.CreateScope())
        {
            var endpoints = scope.ServiceProvider.GetRequiredService<EndpointService>();
            await endpoints.CreateAsync(new CreateEndpointRequest("A", "https://a.example/hook", "*", 1), default);
            await endpoints.CreateAsync(new CreateEndpointRequest("B", "https://b.example/hook", "*", 1), default);

            var ingest = scope.ServiceProvider.GetRequiredService<IngestEventService>();
            var outcome = await ingest.IngestAsync(new IngestEventCommand("order.paid", Payload, "replay-event-key"), default);
            eventId = outcome.Event.Id;
        }

        app.Transport.Handler = _ => new TransportResult(AttemptOutcome.HttpError, 500, 5, null, "HTTP 500");

        await using (var scope = app.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DeliveryDispatcher>().DispatchOnceAsync(default);
        }

        await using (var scope = app.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();
            Assert.Equal(2, await db.Deliveries.CountAsync(d => d.Status == DeliveryStatus.DeadLettered));
        }

        await using (var scope = app.CreateScope())
        {
            var replay = scope.ServiceProvider.GetRequiredService<ReplayService>();
            var replayed = await replay.ReplayEventAsync(eventId, default);
            Assert.Equal(2, replayed);
        }

        await using (var scope = app.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();
            Assert.Equal(2, await db.Deliveries.CountAsync(d => d.Status == DeliveryStatus.Pending));
        }
    }

    [Fact]
    public async Task A_delivery_for_an_inactive_endpoint_is_abandoned_not_retried()
    {
        await using var app = new TestApp();
        var (_, deliveryId) = await SeedAsync(app);

        await using (var scope = app.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();
            var endpoint = await db.Endpoints.SingleAsync();
            endpoint.IsActive = false;
            await db.SaveChangesAsync();
        }

        await using (var scope = app.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<DeliveryDispatcher>().DispatchOnceAsync(default);
        }

        await using (var scope = app.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();
            var delivery = await db.Deliveries.SingleAsync(d => d.Id == deliveryId);
            Assert.Equal(DeliveryStatus.DeadLettered, delivery.Status);
            Assert.Contains("inactive", delivery.LastError);
        }

        Assert.Empty(app.Transport.Requests);
    }
}
