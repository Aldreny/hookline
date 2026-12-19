using Hookline.Api;
using Hookline.Api.BackgroundServices;
using Hookline.Api.Demo;
using Hookline.Api.Endpoints;
using Hookline.Api.Infrastructure;
using Hookline.Application.Deliveries;
using Hookline.Application.Endpoints;
using Hookline.Application.Events;
using Hookline.Infrastructure;
using Microsoft.AspNetCore.HttpOverrides;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration);

// Application services. Each one is a use case; the endpoints below only translate HTTP.
builder.Services.AddScoped<IngestEventService>();
builder.Services.AddScoped<EndpointService>();
builder.Services.AddScoped<ReplayService>();
builder.Services.AddScoped<DeliveryQueryService>();
builder.Services.AddScoped<DeliveryDispatcher>();

builder.Services.AddSingleton<DemoSinkState>();
builder.Services.AddScoped<DemoSinkHandler>();
builder.Services.AddScoped<DemoService>();

builder.Services.AddHostedService<DeliveryDispatcherService>();

builder.Services.AddProblemDetails();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // The public demo is unauthenticated on purpose; the limit keeps one visitor from
    // turning the free instance into a load test.
    options.AddPolicy("demo", context => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("Demo:FiresPerMinute", 12),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    options.AddPolicy("api", context => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 120,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
});

var app = builder.Build();

// Railway terminates TLS at its proxy. The proxy address is not on the loopback list, so the
// known networks are cleared: without that the app still thinks the scheme is http and builds
// http:// subscriber URLs, which the platform then answers with a redirect.
var forwardedHeaders = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedHeaders.KnownNetworks.Clear();
forwardedHeaders.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeaders);

app.UseMiddleware<DomainExceptionMiddleware>();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();

await app.InitializeDatabaseAsync();

app.MapHealthEndpoints();
app.MapEventEndpoints();
app.MapEndpointEndpoints();
app.MapDeliveryEndpoints();
app.MapDemoEndpoints();

app.Run();

/// <summary>Marker for WebApplicationFactory in the integration tests.</summary>
public partial class Program
{
}
