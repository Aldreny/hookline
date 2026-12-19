using Hookline.Application.Abstractions;

namespace Hookline.Infrastructure.Persistence;

public sealed class UnitOfWork : IUnitOfWork
{
    private readonly HooklineDbContext _db;

    public UnitOfWork(HooklineDbContext db) => _db = db;

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => _db.SaveChangesAsync(cancellationToken);
}
