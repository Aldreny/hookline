using Hookline.Application.Abstractions;
using Hookline.Application.Common;
using Hookline.Domain.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Hookline.Infrastructure.Persistence.Repositories;

public sealed class EventRepository : IEventRepository
{
    private readonly HooklineDbContext _db;

    public EventRepository(HooklineDbContext db) => _db = db;

    public async Task<WebhookEvent?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        await _db.Events
            .AsNoTracking()
            .Include(e => e.Deliveries)
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    public async Task<WebhookEvent?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken) =>
        await _db.Events
            .AsNoTracking()
            .Include(e => e.Deliveries)
            .FirstOrDefaultAsync(e => e.IdempotencyKey == idempotencyKey, cancellationToken);

    public async Task<IReadOnlyList<WebhookEvent>> ListRecentAsync(int limit, CancellationToken cancellationToken) =>
        await _db.Events
            .AsNoTracking()
            .OrderByDescending(e => e.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// The event and all of its deliveries are added in one SaveChanges, so ingest is atomic.
    /// A duplicate idempotency key surfaces as a unique index violation and is translated here,
    /// because that is the only place that knows the index's meaning.
    /// </summary>
    public async Task AddAsync(WebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        _db.Events.Add(webhookEvent);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsIdempotencyConflict(exception))
        {
            _db.Entry(webhookEvent).State = EntityState.Detached;
            throw new DuplicateIdempotencyKeyException(webhookEvent.IdempotencyKey);
        }
    }

    private static bool IsIdempotencyConflict(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 } sqlite &&
        sqlite.Message.Contains("idempotency_key", StringComparison.OrdinalIgnoreCase);
}
