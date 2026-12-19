using Hookline.Domain.Entities;
using Hookline.Domain.Enums;

namespace Hookline.Application.Abstractions;

public sealed record DeliveryStatusCounts(int Pending, int InFlight, int Succeeded, int DeadLettered)
{
    public int Total => Pending + InFlight + Succeeded + DeadLettered;
}

public interface IDeliveryRepository
{
    /// <summary>
    /// Atomically takes ownership of due deliveries and increments their attempt counter.
    /// One statement, so two workers cannot claim the same row.
    /// </summary>
    Task<IReadOnlyList<Guid>> ClaimDueAsync(string owner, int limit, TimeSpan lease, DateTime now, CancellationToken cancellationToken);

    Task<Delivery?> GetByIdAsync(Guid id, bool includeAttempts, CancellationToken cancellationToken);

    Task<Delivery?> GetForProcessingAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<Delivery>> ListByEventAsync(Guid eventId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Delivery>> ListAsync(DeliveryStatus? status, Guid? endpointId, int limit, CancellationToken cancellationToken);

    Task AddAttemptAsync(DeliveryAttempt attempt, CancellationToken cancellationToken);

    /// <summary>Conditional update: only a dead lettered delivery can go back to Pending. Returns false when it was not one.</summary>
    Task<bool> ReplayAsync(Guid deliveryId, DateTime now, CancellationToken cancellationToken);

    /// <summary>Replays every dead lettered delivery of one event, returning how many moved.</summary>
    Task<int> ReplayEventAsync(Guid eventId, DateTime now, CancellationToken cancellationToken);

    Task<DeliveryStatusCounts> CountByStatusAsync(CancellationToken cancellationToken);
}
