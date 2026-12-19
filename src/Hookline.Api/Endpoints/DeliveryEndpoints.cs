using Hookline.Api.Infrastructure;
using Hookline.Application.Deliveries;
using Hookline.Domain.Enums;

namespace Hookline.Api.Endpoints;

public static class DeliveryEndpoints
{
    public static IEndpointRouteBuilder MapDeliveryEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/deliveries")
            .RequireRateLimiting("api")
            .AddEndpointFilter<ApiKeyFilter>();

        group.MapGet("/", async (string? status, Guid? endpointId, int? limit, DeliveryQueryService queries, CancellationToken cancellationToken) =>
        {
            DeliveryStatus? parsed = null;
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<DeliveryStatus>(status, ignoreCase: true, out var value))
                {
                    return Results.BadRequest(new { error = "status must be Pending, InFlight, Succeeded or DeadLettered" });
                }

                parsed = value;
            }

            return Results.Ok(await queries.ListDeliveriesAsync(parsed, endpointId, limit ?? 50, cancellationToken));
        });

        group.MapGet("/{id:guid}", async (Guid id, DeliveryQueryService queries, CancellationToken cancellationToken) =>
            Results.Ok(await queries.GetDeliveryAsync(id, cancellationToken)));

        group.MapPost("/{id:guid}/replay", async (Guid id, ReplayService replay, CancellationToken cancellationToken) =>
            Results.Ok(await replay.ReplayDeliveryAsync(id, cancellationToken)));

        return app;
    }
}
