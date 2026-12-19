namespace Hookline.Application.Contracts;

public sealed record CreateEndpointRequest(string Name, string Url, string EventTypes, int? MaxAttempts = null);

public sealed record UpdateEndpointRequest(string Name, string Url, string EventTypes);

public sealed record EndpointDto(
    Guid Id,
    string Name,
    string Url,
    string EventTypes,
    bool IsActive,
    int MaxAttempts,
    string SecretPrefix,
    DateTime? PreviousSecretExpiresAt,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public sealed record EndpointSecretDto(Guid EndpointId, string Secret, string Message);

public sealed record EventDto(
    Guid Id,
    string Type,
    string IdempotencyKey,
    int DeliveryCount,
    DateTime CreatedAt,
    string Payload);

public sealed record AttemptDto(
    int AttemptNumber,
    DateTime StartedAt,
    DateTime CompletedAt,
    int? StatusCode,
    long LatencyMs,
    string? ResponseSnippet,
    string? Error,
    string Outcome,
    long SignatureTimestamp);

public sealed record DeliveryDto(
    Guid Id,
    Guid EventId,
    string EventType,
    Guid EndpointId,
    string? EndpointName,
    string? EndpointUrl,
    string Status,
    int AttemptCount,
    int AttemptsInSeries,
    int MaxAttempts,
    DateTime NextAttemptAt,
    DateTime? CompletedAt,
    int? LastStatusCode,
    string? LastError,
    int ReplayCount,
    DateTime CreatedAt,
    IReadOnlyList<AttemptDto> Attempts);

public sealed record EventWithDeliveriesDto(EventDto Event, IReadOnlyList<DeliveryDto> Deliveries);

public sealed record DeliveryStatsDto(int Pending, int InFlight, int Succeeded, int DeadLettered, int Total);
