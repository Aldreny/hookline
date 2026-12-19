using System.Collections.Concurrent;
using Hookline.Application.Abstractions;
using Hookline.Domain.Entities;
using Hookline.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Hookline.IntegrationTests;

/// <summary>
/// The concurrency claim, proved rather than asserted: several workers claim from the same
/// database at the same time and the union of what they take has to be every delivery exactly
/// once. This runs the real repository and the real SQLite file, so it exercises the statement
/// that production runs, including the write lock and the busy timeout.
/// </summary>
public class ClaimConcurrencyTests
{
    [Fact]
    public async Task Six_workers_claiming_at_once_never_take_the_same_delivery()
    {
        using var app = new HooklineWebApp();
        const int total = 200;
        const int workers = 6;

        Guid eventId;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();
            var now = DateTime.UtcNow;
            var endpoint = WebhookEndpoint.Create("Load test", "https://load.example/hook", "*", "cipher", 3, now);
            var webhookEvent = WebhookEvent.Create("load.test", "{\"n\":1}", "load-key", now);

            db.Endpoints.Add(endpoint);
            db.Events.Add(webhookEvent);

            for (var i = 0; i < total; i++)
            {
                db.Deliveries.Add(Delivery.Create(webhookEvent.Id, endpoint.Id, 3, now.AddMinutes(-1)));
            }

            await db.SaveChangesAsync();
            eventId = webhookEvent.Id;
        }

        var claimed = new ConcurrentBag<Guid>();
        var batchesPerWorker = new ConcurrentDictionary<int, int>();

        var tasks = Enumerable.Range(0, workers).Select(worker => Task.Run(async () =>
        {
            var mine = new List<Guid>();
            var batches = 0;

            while (true)
            {
                using var scope = app.Services.CreateScope();
                var repository = scope.ServiceProvider.GetRequiredService<IDeliveryRepository>();
                var batch = await repository.ClaimDueAsync(
                    $"worker-{worker}",
                    10,
                    TimeSpan.FromMinutes(2),
                    DateTime.UtcNow,
                    CancellationToken.None);

                if (batch.Count == 0)
                {
                    break;
                }

                batches++;
                mine.AddRange(batch);
            }

            batchesPerWorker[worker] = batches;
            foreach (var id in mine)
            {
                claimed.Add(id);
            }
        }));

        await Task.WhenAll(tasks);

        var all = claimed.ToList();
        Assert.Equal(total, all.Count);
        Assert.Equal(total, all.Distinct().Count());

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();
            var stored = db.Deliveries.Where(d => d.EventId == eventId).ToList();

            Assert.All(stored, delivery => Assert.Equal(1, delivery.AttemptCount));
            Assert.All(stored, delivery => Assert.NotNull(delivery.LeaseOwner));
            Assert.Equal(total, stored.Count);
        }

        Assert.True(batchesPerWorker.Count == workers, "every worker finished its loop");
    }
}
