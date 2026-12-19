using Hookline.Api.Infrastructure;
using Hookline.Application.Contracts;
using Hookline.Application.Deliveries;
using Hookline.Application.Endpoints;

namespace Hookline.Api.Endpoints;

public static class EndpointEndpoints
{
    public static IEndpointRouteBuilder MapEndpointEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/endpoints")
            .RequireRateLimiting("api")
            .AddEndpointFilter<ApiKeyFilter>();

        group.MapGet("/", async (DeliveryQueryService queries, CancellationToken cancellationToken) =>
            Results.Ok(await queries.ListEndpointsAsync(cancellationToken)));

        group.MapGet("/{id:guid}", async (Guid id, EndpointService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.GetAsync(id, cancellationToken)).ToDto()));

        group.MapPost("/", async (CreateEndpointBody body, EndpointService service, CancellationToken cancellationToken) =>
        {
            var (endpoint, secret) = await service.CreateAsync(
                new CreateEndpointRequest(body.Name, body.Url, body.EventTypes, body.MaxAttempts),
                cancellationToken);

            return Results.Json(
                new { endpoint = endpoint.ToDto(), secret, note = "This is the only time the secret is shown. Store it in the subscriber's configuration." },
                statusCode: StatusCodes.Status201Created);
        });

        group.MapPatch("/{id:guid}", async (Guid id, UpdateEndpointBody body, EndpointService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.UpdateAsync(id, new UpdateEndpointRequest(body.Name, body.Url, body.EventTypes), cancellationToken)).ToDto()));

        // Rotation keeps the old secret signing for the configured window, so a subscriber can
        // switch over without a gap. The response is the only place the new secret appears.
        group.MapPost("/{id:guid}/rotate-secret", async (Guid id, EndpointService service, CancellationToken cancellationToken) =>
        {
            var (endpoint, secret) = await service.RotateSecretAsync(id, cancellationToken);
            return Results.Ok(new
            {
                endpointId = endpoint.Id,
                secret,
                previousSecretValidUntil = endpoint.PreviousSecretExpiresAt,
                note = "Deliveries are signed with both secrets until previousSecretValidUntil. Update the subscriber, then it can drop the old one."
            });
        });

        group.MapPost("/{id:guid}/disable", async (Guid id, EndpointService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.SetActiveAsync(id, false, cancellationToken)).ToDto()));

        group.MapPost("/{id:guid}/enable", async (Guid id, EndpointService service, CancellationToken cancellationToken) =>
            Results.Ok((await service.SetActiveAsync(id, true, cancellationToken)).ToDto()));

        return app;
    }
}
