using Hookline.Domain.Entities;

namespace Hookline.Application.Abstractions;

public interface IEventRepository
{
    Task<WebhookEvent?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<WebhookEvent?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken);

    Task<IReadOnlyList<WebhookEvent>> ListRecentAsync(int limit, CancellationToken cancellationToken);

    Task AddAsync(WebhookEvent webhookEvent, CancellationToken cancellationToken);
}
