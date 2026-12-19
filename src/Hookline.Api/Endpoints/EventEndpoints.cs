using System.Text;
using Hookline.Api.Infrastructure;
using Hookline.Application.Deliveries;
using Hookline.Application.Events;
using Hookline.Domain.Common;

namespace Hookline.Api.Endpoints;

public static class EventEndpoints
{
    private const int MaxPayloadBytes = 256 * 1024;

    public static IEndpointRouteBuilder MapEventEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/events")
            .RequireRateLimiting("api")
            .AddEndpointFilter<ApiKeyFilter>();

        // The body is the producer's payload, byte for byte: it is what gets signed, so the
        // API never re-serialises it. Type and idempotency key travel in headers.
        group.MapPost("/", async (HttpContext context, IngestEventService service, CancellationToken cancellationToken) =>
        {
            var eventType = context.Request.Headers["X-Event-Type"].ToString();
            var idempotencyKey = context.Request.Headers["Idempotency-Key"].ToString();

            if (string.IsNullOrWhiteSpace(eventType))
            {
                throw new ValidationException("The X-Event-Type header is required.");
            }

            if (string.IsNullOrWhiteSpace(idempotencyKey))
            {
                throw new ValidationException("The Idempotency-Key header is required.");
            }

            var payload = await ReadBodyAsync(context, cancellationToken);

            var outcome = await service.IngestAsync(new IngestEventCommand(eventType, payload, idempotencyKey), cancellationToken);

            var body = new
            {
                @event = outcome.Event.ToDto(),
                duplicate = outcome.Duplicate,
                deliveries = outcome.Deliveries.Select(d =>
                {
                    d.Event = outcome.Event;
                    return d.ToDto();
                })
            };

            return Results.Json(body, statusCode: outcome.Duplicate ? StatusCodes.Status200OK : StatusCodes.Status201Created);
        });

        group.MapGet("/", async (int? limit, DeliveryQueryService queries, CancellationToken cancellationToken) =>
            Results.Ok(await queries.RecentEventsAsync(limit ?? 20, cancellationToken)));

        group.MapGet("/{id:guid}", async (Guid id, DeliveryQueryService queries, CancellationToken cancellationToken) =>
            Results.Ok(await queries.GetEventAsync(id, cancellationToken)));

        group.MapPost("/{id:guid}/replay", async (Guid id, ReplayService replay, CancellationToken cancellationToken) =>
        {
            var replayed = await replay.ReplayEventAsync(id, cancellationToken);
            return Results.Ok(new { eventId = id, replayed });
        });

        return app;
    }

    private static async Task<string> ReadBodyAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength is > MaxPayloadBytes)
        {
            throw new ValidationException($"The payload must be {MaxPayloadBytes / 1024} KB or smaller.");
        }

        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(body))
        {
            throw new ValidationException("The request body is required.");
        }

        if (Encoding.UTF8.GetByteCount(body) > MaxPayloadBytes)
        {
            throw new ValidationException($"The payload must be {MaxPayloadBytes / 1024} KB or smaller.");
        }

        return body;
    }
}
