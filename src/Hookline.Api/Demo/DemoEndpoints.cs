using Hookline.Application.Deliveries;

namespace Hookline.Api.Demo;

public static class DemoEndpoints
{
    public static IEndpointRouteBuilder MapDemoEndpoints(this IEndpointRouteBuilder app)
    {
        // The sink is where deliveries land. It is not rate limited like the page: retries are
        // the point of the demo and a burst of them must not be rejected by our own limiter.
        app.MapPost("/demo/sink/{scenario}", async (string scenario, HttpRequest request, DemoSinkHandler handler, CancellationToken cancellationToken) =>
            await handler.HandleAsync(scenario, request, cancellationToken));

        var group = app.MapGroup("/demo");

        // Only the action that creates work is limited. The page polls its own state while a
        // delivery is in flight, and throttling that would break the thing it is showing.
        group.MapPost("/fire", async (string? scenario, HttpContext context, DemoService demo, CancellationToken cancellationToken) =>
        {
            var result = await demo.FireAsync(scenario ?? DemoService.Healthy, BaseUrl(context.Request), cancellationToken);
            return Results.Ok(result);
        }).RequireRateLimiting("demo");

        group.MapGet("/state/{eventId:guid}", async (Guid eventId, DemoService demo, CancellationToken cancellationToken) =>
            Results.Ok(await demo.GetStateAsync(eventId, cancellationToken)));

        group.MapPost("/replay/{deliveryId:guid}", async (Guid deliveryId, ReplayService replay, CancellationToken cancellationToken) =>
            Results.Ok(await replay.ReplayDeliveryAsync(deliveryId, cancellationToken)));

        group.MapGet("/scenarios", () => Results.Ok(DemoService.AvailableScenarios));

        return app;
    }

    private static string BaseUrl(HttpRequest request) => $"{request.Scheme}://{request.Host}{request.PathBase}";
}
