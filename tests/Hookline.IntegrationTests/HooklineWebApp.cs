using Hookline.Application.Abstractions;
using Hookline.Application.Deliveries;
using Hookline.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hookline.IntegrationTests;

/// <summary>
/// The real application, started the way production starts it, over a throwaway SQLite file.
/// The hosted dispatcher is switched off so each test decides when a dispatch cycle runs, and
/// the outbound HTTP call is replaced with a stub the test controls.
/// </summary>
public sealed class HooklineWebApp : WebApplicationFactory<Program>
{
    public ControllableTransport Transport { get; } = new();

    public string DatabasePath { get; } = Path.Combine(Path.GetTempPath(), $"hookline-int-{Guid.NewGuid():N}.db");

    public string ApiKey { get; } = "test-api-key";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Hookline"] = $"Data Source={DatabasePath}",
                ["Dispatcher:Enabled"] = "false",
                ["Api:Key"] = ApiKey,
                ["Security:EncryptionKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
                ["Delivery:Backoff:BaseDelay"] = "00:00:00.001",
                ["Delivery:Backoff:MaxDelay"] = "00:00:00.010",
                ["Delivery:Backoff:JitterRatio"] = "0",
                ["Delivery:Backoff:MaxAttempts"] = "3",
                ["Delivery:DefaultMaxAttempts"] = "3",
                ["Delivery:PollInterval"] = "00:00:00.050",
                ["Demo:Enabled"] = "true",
                ["Demo:SeedSampleOnStartup"] = "true",
                ["Demo:FlakyFailures"] = "2",
                ["Demo:BrokenFailures"] = "3",
                ["Demo:PublicBaseUrl"] = "http://localhost:8080"
            });
        });

        builder.ConfigureTestServices(services =>
        {
            // The API reads its connection string while registering services, before the test
            // configuration source is merged in, so the database is re-pointed here instead.
            services.RemoveAll<DbContextOptions<HooklineDbContext>>();
            services.RemoveAll<HooklineDbContext>();
            services.AddDbContext<HooklineDbContext>((provider, options) =>
            {
                options.UseSqlite($"Data Source={DatabasePath}");
                options.AddInterceptors(provider.GetRequiredService<SqlitePragmaInterceptor>());
            });

            services.RemoveAll<IDeliveryTransport>();
            services.AddSingleton<IDeliveryTransport>(Transport);
        });
    }

    /// <summary>Runs exactly one dispatch cycle in its own scope, like one turn of the hosted service.</summary>
    public async Task<int> DispatchAsync()
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<DeliveryDispatcher>().DispatchOnceAsync(CancellationToken.None);
    }

    public HttpClient CreateApiClient()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiKey);
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing && File.Exists(DatabasePath))
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                File.Delete(DatabasePath);
            }
            catch (IOException)
            {
                // A pooled handle can outlive the factory; the file lives in temp.
            }
        }
    }
}

/// <summary>Transport stub: returns whatever the test says, and records the signed requests.</summary>
public sealed class ControllableTransport : IDeliveryTransport
{
    private readonly List<TransportRequest> _requests = new();

    public IReadOnlyList<TransportRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return _requests.ToArray();
            }
        }
    }

    public Func<TransportRequest, TransportResult> Handler { get; set; } =
        request => new TransportResult(Hookline.Domain.Enums.AttemptOutcome.Succeeded, 200, 9, "{\"ok\":true}", null);

    public Task<TransportResult> SendAsync(TransportRequest request, CancellationToken cancellationToken)
    {
        lock (_requests)
        {
            _requests.Add(request);
        }

        return Task.FromResult(Handler(request));
    }
}
