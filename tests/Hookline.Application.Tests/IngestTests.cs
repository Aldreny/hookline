using Hookline.Application.Contracts;
using Hookline.Application.Endpoints;
using Hookline.Application.Events;
using Hookline.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hookline.Application.Tests;

public class IngestTests
{
    private const string Payload = "{\"orderId\":\"A-1\",\"amount\":4900}";

    [Fact]
    public async Task The_same_idempotency_key_creates_one_event_and_one_set_of_deliveries()
    {
        await using var app = new TestApp();
        Guid endpointId;

        await using (var scope = app.CreateScope())
        {
            var endpoints = scope.ServiceProvider.GetRequiredService<EndpointService>();
            var (endpoint, _) = await endpoints.CreateAsync(new CreateEndpointRequest("Shop", "https://shop.example/hook", "*"), default);
            endpointId = endpoint.Id;
        }

        await using (var scope = app.CreateScope())
        {
            var ingest = scope.ServiceProvider.GetRequiredService<IngestEventService>();
            var first = await ingest.IngestAsync(new IngestEventCommand("order.paid", Payload, "producer-key-1"), default);
            var second = await ingest.IngestAsync(new IngestEventCommand("order.paid", Payload, "producer-key-1"), default);

            Assert.False(first.Duplicate);
            Assert.True(second.Duplicate);
            Assert.Equal(first.Event.Id, second.Event.Id);
            Assert.Single(first.Deliveries);
        }

        await using (var scope = app.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();
            Assert.Equal(1, await db.Events.CountAsync());
            Assert.Equal(1, await db.Deliveries.CountAsync());
            Assert.Equal(endpointId, (await db.Deliveries.SingleAsync()).EndpointId);
        }
    }

    [Fact]
    public async Task Concurrent_retries_of_the_same_key_still_produce_one_event()
    {
        await using var app = new TestApp();

        await using (var scope = app.CreateScope())
        {
            var endpoints = scope.ServiceProvider.GetRequiredService<EndpointService>();
            await endpoints.CreateAsync(new CreateEndpointRequest("Shop", "https://shop.example/hook", "*"), default);
        }

        var results = new List<IngestOutcome>();

        // Eight producers retrying the same request at the same time, each on its own scope
        // (one connection each): the unique index has to settle the race.
        var tasks = Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var scope = app.CreateScope();
            var ingest = scope.ServiceProvider.GetRequiredService<IngestEventService>();
            var outcome = await ingest.IngestAsync(new IngestEventCommand("order.paid", Payload, "race-key"), default);
            lock (results)
            {
                results.Add(outcome);
            }
        });

        await Task.WhenAll(tasks);

        Assert.Equal(8, results.Count);
        Assert.Single(results.Where(r => !r.Duplicate));
        Assert.Single(results.Select(r => r.Event.Id).Distinct());

        await using (var scope = app.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();
            Assert.Equal(1, await db.Events.CountAsync());
            Assert.Equal(1, await db.Deliveries.CountAsync());
        }
    }

    [Fact]
    public async Task Fan_out_follows_the_subscription_patterns()
    {
        await using var app = new TestApp();

        await using (var scope = app.CreateScope())
        {
            var endpoints = scope.ServiceProvider.GetRequiredService<EndpointService>();
            await endpoints.CreateAsync(new CreateEndpointRequest("Everything", "https://a.example/hook", "*"), default);
            await endpoints.CreateAsync(new CreateEndpointRequest("Orders", "https://b.example/hook", "order.*"), default);
            await endpoints.CreateAsync(new CreateEndpointRequest("Invoices", "https://c.example/hook", "invoice.paid"), default);
        }

        await using (var scope = app.CreateScope())
        {
            var ingest = scope.ServiceProvider.GetRequiredService<IngestEventService>();

            var order = await ingest.IngestAsync(new IngestEventCommand("order.paid", Payload, "k1"), default);
            var invoice = await ingest.IngestAsync(new IngestEventCommand("invoice.paid", Payload, "k2"), default);
            var user = await ingest.IngestAsync(new IngestEventCommand("user.created", Payload, "k3"), default);

            Assert.Equal(2, order.Deliveries.Count);
            Assert.Equal(2, invoice.Deliveries.Count);
            Assert.Single(user.Deliveries);
        }
    }

    [Fact]
    public async Task Ingest_rejects_a_payload_that_is_not_json()
    {
        await using var app = new TestApp();
        await using var scope = app.CreateScope();
        var ingest = scope.ServiceProvider.GetRequiredService<IngestEventService>();

        await Assert.ThrowsAsync<Hookline.Domain.Common.ValidationException>(() =>
            ingest.IngestAsync(new IngestEventCommand("order.paid", "not-json", "k1"), default));
    }

    [Fact]
    public async Task Ingest_without_subscribers_keeps_the_event_with_zero_deliveries()
    {
        await using var app = new TestApp();
        await using var scope = app.CreateScope();
        var ingest = scope.ServiceProvider.GetRequiredService<IngestEventService>();

        var outcome = await ingest.IngestAsync(new IngestEventCommand("order.paid", Payload, "k1"), default);

        Assert.Empty(outcome.Deliveries);
        Assert.Equal(0, outcome.Event.DeliveryCount);
    }
}
