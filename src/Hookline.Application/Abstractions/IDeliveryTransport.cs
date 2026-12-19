using Hookline.Domain.Enums;

namespace Hookline.Application.Abstractions;

/// <summary>One signed HTTP POST to a subscriber.</summary>
public sealed record TransportRequest(
    string Url,
    string Body,
    Guid EventId,
    string EventType,
    Guid DeliveryId,
    int AttemptNumber,
    long Timestamp,
    string SignatureHeader);

public sealed record TransportResult(
    AttemptOutcome Outcome,
    int? StatusCode,
    long LatencyMs,
    string? ResponseSnippet,
    string? Error)
{
    public bool IsSuccess => Outcome == AttemptOutcome.Succeeded;
}

/// <summary>
/// The outbound edge. Kept behind an interface so the dispatcher can be tested without a
/// network and so a future variant (a different HTTP client, a proxy) is one class.
/// </summary>
public interface IDeliveryTransport
{
    Task<TransportResult> SendAsync(TransportRequest request, CancellationToken cancellationToken);
}
