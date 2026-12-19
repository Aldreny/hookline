using Hookline.Domain.Entities;

namespace Hookline.Application.Abstractions;

public interface IEndpointRepository
{
    Task<WebhookEndpoint?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<WebhookEndpoint>> ListAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<WebhookEndpoint>> ListActiveSubscribedToAsync(string eventType, CancellationToken cancellationToken);

    Task<IReadOnlyList<WebhookEndpoint>> ListWithExpiredRotationAsync(DateTime now, int limit, CancellationToken cancellationToken);

    Task AddAsync(WebhookEndpoint endpoint, CancellationToken cancellationToken);
}
