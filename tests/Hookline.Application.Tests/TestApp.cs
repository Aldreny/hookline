using Hookline.Application.Abstractions;
using Hookline.Application.Deliveries;
using Hookline.Application.Endpoints;
using Hookline.Application.Events;
using Hookline.Infrastructure;
using Hookline.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hookline.Application.Tests;

/// <summary>Clock the tests control, so a retry schedule can be walked without waiting.</summary>
public sealed class TestClock : IClock
{
    public DateTime UtcNow { get; set; } = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
}

/// <summary>Stands in for the outbound HTTP call and remembers what was sent.</summary>
public sealed class RecordingTransport : IDeliveryTransport
{
    public List<TransportRequest> Requests { get; } = new();

    public Func<TransportRequest, TransportResult> Handler { get; set; } =
        request => new TransportResult(Hookline.Domain.Enums.AttemptOutcome.Succeeded, 200, 12, "{\"ok\":true}", null);

    public Task<TransportResult> SendAsync(TransportRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(Handler(request));
    }
}

/// <summary>
/// A real object graph over a throwaway SQLite file: real repositories, real EF Core, real schema,
/// with only the clock and the network replaced. Tests exercise the application services the way
/// the API does, one scope per request.
/// </summary>
public sealed class TestApp : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    public TestApp(Action<Dictionary<string, string?>>? configure = null)
    {
        DatabasePath = Path.Combine(Path.GetTempPath(), $"hookline-test-{Guid.NewGuid():N}.db");

        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Hookline"] = $"Data Source={DatabasePath}",
            ["Delivery:Backoff:BaseDelay"] = "00:00:10",
            ["Delivery:Backoff:Multiplier"] = "2",
            ["Delivery:Backoff:MaxDelay"] = "00:10:00",
            ["Delivery:Backoff:JitterRatio"] = "0",
            ["Delivery:Backoff:MaxAttempts"] = "3",
            ["Delivery:LeaseDuration"] = "00:02:00",
            ["Delivery:DefaultMaxAttempts"] = "3"
        };

        configure?.Invoke(settings);

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
        services.AddInfrastructure(configuration);

        services.AddScoped<IngestEventService>();
        services.AddScoped<EndpointService>();
        services.AddScoped<ReplayService>();
        services.AddScoped<DeliveryQueryService>();
        services.AddScoped<DeliveryDispatcher>();

        services.AddSingleton<IClock>(Clock);
        services.AddSingleton<IDeliveryTransport>(Transport);

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<HooklineDbContext>().Database.EnsureCreated();
    }

    public string DatabasePath { get; }

    public TestClock Clock { get; } = new();

    public RecordingTransport Transport { get; } = new();

    public AsyncServiceScope CreateScope() => _provider.CreateAsyncScope();

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(DatabasePath))
        {
            File.Delete(DatabasePath);
        }
    }
}
