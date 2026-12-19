using System.Text.Json;
using Hookline.Application.Abstractions;
using Hookline.Application.Common;
using Hookline.Domain.Common;
using Hookline.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Hookline.Application.Events;

public sealed record IngestEventCommand(string Type, string Payload, string IdempotencyKey);

public sealed record IngestOutcome(WebhookEvent Event, bool Duplicate, IReadOnlyList<Delivery> Deliveries);

/// <summary>
/// Accepts an event, fans it out to every matching endpoint, and makes the whole thing
/// idempotent on the producer's key. The event row and its deliveries are written by a
/// single SaveChanges, so a crash cannot leave an accepted event with no deliveries.
/// </summary>
public sealed class IngestEventService
{
    private readonly IEventRepository _events;
    private readonly IEndpointRepository _endpoints;
    private readonly IClock _clock;
    private readonly ILogger<IngestEventService> _logger;

    public IngestEventService(
        IEventRepository events,
        IEndpointRepository endpoints,
        IClock clock,
        ILogger<IngestEventService> logger)
    {
        _events = events;
        _endpoints = endpoints;
        _clock = clock;
        _logger = logger;
    }

    public async Task<IngestOutcome> IngestAsync(IngestEventCommand command, CancellationToken cancellationToken)
    {
        EnsureValidJson(command.Payload);

        var existing = await _events.GetByIdempotencyKeyAsync(command.IdempotencyKey, cancellationToken);
        if (existing is not null)
        {
            _logger.LogInformation("Idempotent replay of key {Key}, returning event {EventId}", command.IdempotencyKey, existing.Id);
            return new IngestOutcome(existing, true, existing.Deliveries);
        }

        var now = _clock.UtcNow;
        var webhookEvent = WebhookEvent.Create(command.Type, command.Payload, command.IdempotencyKey, now);

        var subscribers = await _endpoints.ListActiveSubscribedToAsync(webhookEvent.Type, cancellationToken);
        foreach (var endpoint in subscribers)
        {
            webhookEvent.Deliveries.Add(Delivery.Create(webhookEvent.Id, endpoint.Id, endpoint.MaxAttempts, now));
        }

        webhookEvent.DeliveryCount = subscribers.Count;

        try
        {
            // The event row and every delivery row are written by one SaveChanges inside the
            // repository, so a crash cannot leave an accepted event with nothing to deliver.
            await _events.AddAsync(webhookEvent, cancellationToken);
        }
        catch (DuplicateIdempotencyKeyException)
        {
            // Two identical producer retries raced past the first lookup. The unique index
            // decided the winner; return the event it created.
            var winner = await _events.GetByIdempotencyKeyAsync(command.IdempotencyKey, cancellationToken)
                ?? throw new ConflictException("The idempotency key was rejected but no existing event could be found.");

            return new IngestOutcome(winner, true, winner.Deliveries);
        }

        _logger.LogInformation(
            "Accepted event {EventId} of type {Type}, fanned out to {Count} endpoints",
            webhookEvent.Id,
            webhookEvent.Type,
            webhookEvent.DeliveryCount);

        return new IngestOutcome(webhookEvent, false, webhookEvent.Deliveries);
    }

    private static void EnsureValidJson(string payload)
    {
        try
        {
            using var _ = JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            throw new ValidationException("The payload must be valid JSON: subscribers verify a signature over these exact bytes.");
        }
    }
}
