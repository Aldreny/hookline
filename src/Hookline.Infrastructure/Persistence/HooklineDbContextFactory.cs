using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hookline.Infrastructure.Persistence;

/// <summary>
/// Used only by `dotnet ef` when generating migrations, so the tool does not need the API's
/// configuration or a running database.
/// </summary>
public sealed class HooklineDbContextFactory : IDesignTimeDbContextFactory<HooklineDbContext>
{
    public HooklineDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<HooklineDbContext>()
            .UseSqlite("Data Source=hookline-design.db")
            .Options;

        return new HooklineDbContext(options);
    }
}
