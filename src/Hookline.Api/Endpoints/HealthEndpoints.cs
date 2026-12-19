using Hookline.Application.Deliveries;
using Hookline.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hookline.Api.Endpoints;

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        // Railway's health check hits this. It reports database reachability and queue depth,
        // which is also the first thing worth looking at when a delivery is late.
        app.MapGet("/health", async (HooklineDbContext db, DeliveryQueryService queries, CancellationToken cancellationToken) =>
        {
            var canConnect = await db.Database.CanConnectAsync(cancellationToken);
            var stats = canConnect
                ? await queries.StatsAsync(cancellationToken)
                : null;

            var payload = new
            {
                status = canConnect ? "healthy" : "degraded",
                database = canConnect ? "ok" : "unreachable",
                queue = stats,
                utcNow = DateTime.UtcNow
            };

            return Results.Json(payload, statusCode: canConnect ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        });

        return app;
    }
}
