using Hookline.Api.Demo;
using Hookline.Application.Options;
using Hookline.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hookline.Api;

public static class DatabaseInitializer
{
    /// <summary>
    /// Prepares the database and the demo subscribers. Migrations are applied when the project
    /// has them, otherwise the schema is created from the model, which is what the tests and a
    /// throwaway SQLite file on Railway need.
    /// </summary>
    public static async Task InitializeDatabaseAsync(this WebApplication app, CancellationToken cancellationToken = default)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HooklineDbContext>();

        if (db.Database.GetMigrations().Any())
        {
            await db.Database.MigrateAsync(cancellationToken);
        }
        else
        {
            await db.Database.EnsureCreatedAsync(cancellationToken);
        }

        var demoOptions = scope.ServiceProvider.GetRequiredService<IOptions<DemoOptions>>().Value;
        if (!demoOptions.Enabled)
        {
            return;
        }

        // Railway publishes the service domain as an environment variable; locally we fall back
        // to the development URL. Firing a scenario also refreshes the URLs from the live host,
        // so this only has to be roughly right.
        var baseUrl = app.Configuration["Demo:PublicBaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            var railwayDomain = Environment.GetEnvironmentVariable("RAILWAY_PUBLIC_DOMAIN");
            baseUrl = !string.IsNullOrWhiteSpace(railwayDomain)
                ? $"https://{railwayDomain}"
                : app.Configuration["Urls"]?.Split(';').FirstOrDefault() ?? "http://localhost:8080";
        }

        var demo = scope.ServiceProvider.GetRequiredService<DemoService>();
        await demo.EnsureEndpointsAsync(baseUrl, cancellationToken);

        app.Logger.LogInformation("Database ready at {ConnectionString}", db.Database.GetConnectionString());
    }
}
