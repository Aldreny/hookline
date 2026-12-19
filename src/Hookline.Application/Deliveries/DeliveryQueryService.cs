using Hookline.Application.Abstractions;
using Hookline.Application.Contracts;
using Hookline.Domain.Common;
using Hookline.Domain.Enums;

namespace Hookline.Application.Deliveries;

/// <summary>Read side used by the API and the demo page. No state changes here.</summary>
public sealed class DeliveryQueryService
{
    private readonly IDeliveryRepository _deliveries;
    private readonly IEventRepository _events;
    private readonly IEndpointRepository _endpoints;

    public DeliveryQueryService(IDeliveryRepository deliveries, IEventRepository events, IEndpointRepository endpoints)
    {
        _deliveries = deliveries;
        _events = events;
        _endpoints = endpoints;
    }

    public async Task<DeliveryDto> GetDeliveryAsync(Guid id, CancellationToken cancellationToken)
    {
        var delivery = await _deliveries.GetByIdAsync(id, true, cancellationToken)
            ?? throw new NotFoundException($"Delivery {id} was not found.");

        return delivery.ToDto();
    }

    public async Task<IReadOnlyList<DeliveryDto>> ListDeliveriesAsync(
        DeliveryStatus? status,
        Guid? endpointId,
        int limit,
        CancellationToken cancellationToken)
    {
        var deliveries = await _deliveries.ListAsync(status, endpointId, Math.Clamp(limit, 1, 200), cancellationToken);
        return deliveries.Select(d => d.ToDto()).ToList();
    }

    public async Task<IReadOnlyList<DeliveryDto>> ListEventDeliveriesAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var deliveries = await _deliveries.ListByEventAsync(eventId, cancellationToken);
        return deliveries.Select(d => d.ToDto()).ToList();
    }

    public async Task<EventWithDeliveriesDto> GetEventAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var webhookEvent = await _events.GetByIdAsync(eventId, cancellationToken)
            ?? throw new NotFoundException($"Event {eventId} was not found.");

        var deliveries = await _deliveries.ListByEventAsync(eventId, cancellationToken);
        return new EventWithDeliveriesDto(webhookEvent.ToDto(), deliveries.Select(d => d.ToDto()).ToList());
    }

    public async Task<IReadOnlyList<EventDto>> RecentEventsAsync(int limit, CancellationToken cancellationToken)
    {
        var events = await _events.ListRecentAsync(Math.Clamp(limit, 1, 100), cancellationToken);
        return events.Select(e => e.ToDto()).ToList();
    }

    public async Task<IReadOnlyList<EndpointDto>> ListEndpointsAsync(CancellationToken cancellationToken)
    {
        var endpoints = await _endpoints.ListAsync(cancellationToken);
        return endpoints.Select(e => e.ToDto()).ToList();
    }

    public async Task<DeliveryStatsDto> StatsAsync(CancellationToken cancellationToken)
    {
        var counts = await _deliveries.CountByStatusAsync(cancellationToken);
        return new DeliveryStatsDto(counts.Pending, counts.InFlight, counts.Succeeded, counts.DeadLettered, counts.Total);
    }
}
