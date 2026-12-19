using Hookline.Application.Abstractions;
using Hookline.Application.Contracts;
using Hookline.Domain.Common;

namespace Hookline.Application.Deliveries;

/// <summary>
/// Operator replay. The move itself is a conditional UPDATE in the store, so two operators
/// pressing replay at the same time cannot both win: the second sees zero rows and gets a 409.
/// </summary>
public sealed class ReplayService
{
    private readonly IDeliveryRepository _deliveries;
    private readonly IEventRepository _events;
    private readonly IClock _clock;

    public ReplayService(IDeliveryRepository deliveries, IEventRepository events, IClock clock)
    {
        _deliveries = deliveries;
        _events = events;
        _clock = clock;
    }

    public async Task<DeliveryDto> ReplayDeliveryAsync(Guid deliveryId, CancellationToken cancellationToken)
    {
        var delivery = await _deliveries.GetByIdAsync(deliveryId, false, cancellationToken)
            ?? throw new NotFoundException($"Delivery {deliveryId} was not found.");

        var moved = await _deliveries.ReplayAsync(deliveryId, _clock.UtcNow, cancellationToken);
        if (!moved)
        {
            throw new ConflictException($"Only dead lettered deliveries can be replayed (current status: {delivery.Status}).");
        }

        var updated = await _deliveries.GetByIdAsync(deliveryId, true, cancellationToken)
            ?? throw new NotFoundException($"Delivery {deliveryId} disappeared during replay.");

        return updated.ToDto();
    }

    /// <summary>Replays every dead lettered delivery of an event. Returns how many moved.</summary>
    public async Task<int> ReplayEventAsync(Guid eventId, CancellationToken cancellationToken)
    {
        _ = await _events.GetByIdAsync(eventId, cancellationToken)
            ?? throw new NotFoundException($"Event {eventId} was not found.");

        return await _deliveries.ReplayEventAsync(eventId, _clock.UtcNow, cancellationToken);
    }
}
