using System.Text;
using Hookline.Application.Abstractions;
using Hookline.Application.Options;
using Hookline.Domain.Security;
using Microsoft.Extensions.Options;

namespace Hookline.Api.Demo;

/// <summary>
/// The demo subscriber. It is a real receiver: it reads the raw body, rebuilds the HMAC with the
/// endpoint's own secret through the same verifier the README documents, enforces the timestamp
/// tolerance, and only then decides to accept or fail. That is what makes the demo a proof of the
/// signing scheme rather than a picture of one.
/// </summary>
public sealed class DemoSinkHandler
{
    private readonly IDeliveryRepository _deliveries;
    private readonly ISecretProtector _protector;
    private readonly DemoSinkState _state;
    private readonly DemoOptions _options;
    private readonly DeliveryOptions _delivery;
    private readonly ILogger<DemoSinkHandler> _logger;

    public DemoSinkHandler(
        IDeliveryRepository deliveries,
        ISecretProtector protector,
        DemoSinkState state,
        IOptions<DemoOptions> options,
        IOptions<DeliveryOptions> delivery,
        ILogger<DemoSinkHandler> logger)
    {
        _deliveries = deliveries;
        _protector = protector;
        _state = state;
        _options = options.Value;
        _delivery = delivery.Value;
        _logger = logger;
    }

    public async Task<IResult> HandleAsync(string scenario, HttpRequest request, CancellationToken cancellationToken)
    {
        string body;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8))
        {
            body = await reader.ReadToEndAsync(cancellationToken);
        }

        var deliveryId = ParseGuid(request.Headers[WebhookSigner.DeliveryIdHeader]);
        var eventId = ParseGuid(request.Headers[WebhookSigner.EventIdHeader]);
        var signature = request.Headers[WebhookSigner.SignatureHeader].ToString();

        if (deliveryId is null || eventId is null)
        {
            return Results.Json(new { error = "missing X-Hookline-Delivery-Id or X-Hookline-Event-Id" }, statusCode: 400);
        }

        var delivery = await _deliveries.GetByIdAsync(deliveryId.Value, false, cancellationToken);
        if (delivery?.Endpoint is null)
        {
            return Results.Json(new { error = "unknown delivery" }, statusCode: 404);
        }

        var currentSecret = _protector.Unprotect(delivery.Endpoint.SecretCipher);
        var verified = SignatureVerifier.Verify(
            currentSecret,
            signature,
            eventId.Value,
            body,
            DateTimeOffset.UtcNow,
            _delivery.SignatureTolerance,
            out var reason);

        if (!verified && delivery.Endpoint.IsPreviousSecretUsable(DateTime.UtcNow))
        {
            verified = SignatureVerifier.Verify(
                _protector.Unprotect(delivery.Endpoint.PreviousSecretCipher!),
                signature,
                eventId.Value,
                body,
                DateTimeOffset.UtcNow,
                _delivery.SignatureTolerance,
                out reason);
        }

        var attempt = _state.NextAttempt(deliveryId.Value);

        var shouldFail = scenario switch
        {
            "flaky" => attempt <= _options.FlakyFailures,
            "broken" => attempt <= _options.BrokenFailures,
            _ => false
        };

        var status = !verified ? StatusCodes.Status401Unauthorized : shouldFail ? StatusCodes.Status500InternalServerError : StatusCodes.Status200OK;

        _state.Record(new SinkObservation(deliveryId.Value, attempt, status, verified, reason, signature, DateTime.UtcNow));

        if (!verified)
        {
            _logger.LogWarning("Demo sink rejected delivery {DeliveryId}: {Reason}", deliveryId, reason);
            return Results.Json(new { error = "signature verification failed", reason }, statusCode: status);
        }

        if (shouldFail)
        {
            return Results.Json(
                new { error = "simulated subscriber outage", attempt, signature = "verified" },
                statusCode: status);
        }

        return Results.Json(
            new { received = true, scenario, attempt, signature = "verified", receivedAt = DateTime.UtcNow },
            statusCode: status);
    }

    private static Guid? ParseGuid(string? value) =>
        Guid.TryParse(value, out var parsed) ? parsed : null;
}
