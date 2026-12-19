using Hookline.Application.Abstractions;
using Hookline.Domain.Entities;
using Hookline.Domain.Events;
using Microsoft.EntityFrameworkCore;

namespace Hookline.Infrastructure.Persistence.Repositories;

public sealed class EndpointRepository : IEndpointRepository
{
    private readonly HooklineDbContext _db;

    public EndpointRepository(HooklineDbContext db) => _db = db;

    public async Task<WebhookEndpoint?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        await _db.Endpoints.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    public async Task<IReadOnlyList<WebhookEndpoint>> ListAsync(CancellationToken cancellationToken) =>
        await _db.Endpoints
            .AsNoTracking()
            .OrderBy(e => e.Name)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// Subscription patterns are matched in memory: the pattern language is a domain rule, and
    /// expressing it in SQL would put it in a second place. Endpoint counts are small; if that
    /// stops being true, cache the active set and invalidate on write.
    /// </summary>
    public async Task<IReadOnlyList<WebhookEndpoint>> ListActiveSubscribedToAsync(string eventType, CancellationToken cancellationToken)
    {
        var active = await _db.Endpoints
            .AsNoTracking()
            .Where(e => e.IsActive)
            .ToListAsync(cancellationToken);

        return active.Where(e => EventTypeMatcher.Matches(e.EventTypes, eventType)).ToList();
    }

    public async Task<IReadOnlyList<WebhookEndpoint>> ListWithExpiredRotationAsync(DateTime now, int limit, CancellationToken cancellationToken) =>
        await _db.Endpoints
            .Where(e => e.PreviousSecretCipher != null && e.PreviousSecretExpiresAt != null && e.PreviousSecretExpiresAt <= now)
            .OrderBy(e => e.PreviousSecretExpiresAt)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(WebhookEndpoint endpoint, CancellationToken cancellationToken)
    {
        _db.Endpoints.Add(endpoint);
        await Task.CompletedTask;
    }
}
