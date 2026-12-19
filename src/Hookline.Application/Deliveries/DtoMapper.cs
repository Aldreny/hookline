using Hookline.Application.Contracts;
using Hookline.Domain.Entities;

namespace Hookline.Application.Deliveries;

/// <summary>One place that turns entities into the shapes the API and the demo page return.</summary>
public static class DtoMapper
{
    public static EndpointDto ToDto(this WebhookEndpoint endpoint) => new(
        endpoint.Id,
        endpoint.Name,
        endpoint.Url,
        endpoint.EventTypes,
        endpoint.IsActive,
        endpoint.MaxAttempts,
        SecretPrefix(endpoint.SecretCipher),
        endpoint.PreviousSecretExpiresAt,
        endpoint.CreatedAt,
        endpoint.UpdatedAt);

    public static EventDto ToDto(this WebhookEvent webhookEvent) => new(
        webhookEvent.Id,
        webhookEvent.Type,
        webhookEvent.IdempotencyKey,
        webhookEvent.DeliveryCount,
        webhookEvent.CreatedAt,
        webhookEvent.Payload);

    public static AttemptDto ToDto(this DeliveryAttempt attempt) => new(
        attempt.AttemptNumber,
        attempt.StartedAt,
        attempt.CompletedAt,
        attempt.StatusCode,
        attempt.LatencyMs,
        attempt.ResponseSnippet,
        attempt.Error,
        attempt.Outcome.ToString(),
        attempt.SignatureTimestamp);

    public static DeliveryDto ToDto(this Delivery delivery) => new(
        delivery.Id,
        delivery.EventId,
        delivery.Event?.Type ?? string.Empty,
        delivery.EndpointId,
        delivery.Endpoint?.Name,
        delivery.Endpoint?.Url,
        delivery.Status.ToString(),
        delivery.AttemptCount,
        Math.Max(0, delivery.AttemptCount - (delivery.AttemptCeiling - delivery.MaxAttempts)),
        delivery.MaxAttempts,
        delivery.NextAttemptAt,
        delivery.CompletedAt,
        delivery.LastStatusCode,
        delivery.LastError,
        delivery.ReplayCount,
        delivery.CreatedAt,
        delivery.Attempts
            .OrderBy(a => a.AttemptNumber)
            .Select(a => a.ToDto())
            .ToList());

    /// <summary>
    /// Cipher text carries a version prefix; the prefix shown in listings is a stable
    /// fingerprint that lets an operator match a secret to the one they pasted, without
    /// the API ever returning the secret itself.
    /// </summary>
    private static string SecretPrefix(string cipher)
    {
        if (string.IsNullOrEmpty(cipher))
        {
            return string.Empty;
        }

        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(cipher));
        return "whsec_…" + Convert.ToHexString(hash)[..6].ToLowerInvariant();
    }
}
