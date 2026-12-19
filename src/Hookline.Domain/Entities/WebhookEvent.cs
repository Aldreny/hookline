using Hookline.Domain.Common;

namespace Hookline.Domain.Entities;

/// <summary>
/// An event accepted from a producer. The payload is stored verbatim: subscribers verify a
/// signature over the exact bytes that were accepted, so re-serialising it later would be a bug.
/// </summary>
public class WebhookEvent : Entity
{
    public string Type { get; set; } = string.Empty;

    /// <summary>Raw JSON body exactly as accepted.</summary>
    public string Payload { get; set; } = string.Empty;

    /// <summary>Producer supplied key that makes ingest idempotent. Unique.</summary>
    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>How many endpoints this event fanned out to at ingest time.</summary>
    public int DeliveryCount { get; set; }

    public List<Delivery> Deliveries { get; set; } = new();

    public static WebhookEvent Create(string type, string payload, string idempotencyKey, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            throw new ValidationException("Event type is required.");
        }

        if (type.Length > 100 || !type.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            throw new ValidationException("Event type may only contain letters, digits, dots, dashes and underscores.");
        }

        if (string.IsNullOrWhiteSpace(payload))
        {
            throw new ValidationException("Event payload is required.");
        }

        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw new ValidationException("The Idempotency-Key header is required so a producer retry cannot create a duplicate event.");
        }

        if (idempotencyKey.Length > 200)
        {
            throw new ValidationException("Idempotency key must be 200 characters or fewer.");
        }

        return new WebhookEvent
        {
            Type = type.Trim(),
            Payload = payload,
            IdempotencyKey = idempotencyKey.Trim(),
            CreatedAt = now,
            UpdatedAt = now
        };
    }
}
