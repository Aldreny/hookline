using Hookline.Application.Abstractions;
using Hookline.Application.Options;
using Hookline.Infrastructure.Http;
using Hookline.Infrastructure.Persistence;
using Hookline.Infrastructure.Persistence.Repositories;
using Hookline.Infrastructure.Security;
using Hookline.Infrastructure.Time;
using Hookline.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hookline.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Wires the adapters behind the interfaces the application layer declares. This is the only
    /// file that knows which database, which HTTP client and which clock the app is using.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SecurityOptions>(configuration.GetSection(SecurityOptions.SectionName));
        services.Configure<DeliveryOptions>(configuration.GetSection(DeliveryOptions.SectionName));
        services.Configure<DispatcherOptions>(configuration.GetSection(DispatcherOptions.SectionName));
        services.Configure<DemoOptions>(configuration.GetSection(DemoOptions.SectionName));

        var connectionString = configuration.GetConnectionString("Hookline");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            var path = configuration["Storage:DatabasePath"] ?? "data/hookline.db";
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            connectionString = $"Data Source={path}";
        }

        services.AddSingleton<SqlitePragmaInterceptor>();

        services.AddDbContext<HooklineDbContext>((provider, options) =>
        {
            options.UseSqlite(connectionString, sqlite => sqlite.CommandTimeout(30));
            options.AddInterceptors(provider.GetRequiredService<SqlitePragmaInterceptor>());
        });

        services.AddScoped<IEventRepository, EventRepository>();
        services.AddScoped<IEndpointRepository, EndpointRepository>();
        services.AddScoped<IDeliveryRepository, DeliveryRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IWorkerIdentity, WorkerIdentity>();
        services.AddSingleton<ISecretProtector, AesGcmSecretProtector>();

        services.AddHttpClient<IDeliveryTransport, HttpDeliveryTransport>((provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<DeliveryOptions>>().Value;
            client.Timeout = options.RequestTimeout;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Hookline/1.0");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false
        });

        return services;
    }
}
