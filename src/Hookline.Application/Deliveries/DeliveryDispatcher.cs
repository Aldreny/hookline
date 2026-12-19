using Hookline.Application.Abstractions;
using Hookline.Application.Options;
using Hookline.Domain.Entities;
using Hookline.Domain.Enums;
using Hookline.Domain.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hookline.Application.Deliveries;

/// <summary>
/// One dispatch cycle: claim due deliveries, send each one, record the attempt and decide
/// whether it retries or dies. Everything that makes a claim safe lives in the repository
/// (a single conditional UPDATE); this class only decides what to do with what it owns.
/// </summary>
public sealed class DeliveryDispatcher
{
    private readonly IDeliveryRepository _deliveries;
    private readonly IDeliveryTransport _transport;
    private readonly ISecretProtector _protector;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly IWorkerIdentity _worker;
    private readonly DeliveryOptions _options;
    private readonly ILogger<DeliveryDispatcher> _logger;

    public DeliveryDispatcher(
        IDeliveryRepository deliveries,
        IDeliveryTransport transport,
        ISecretProtector protector,
        IUnitOfWork unitOfWork,
        IClock clock,
        IWorkerIdentity worker,
        IOptions<DeliveryOptions> options,
        ILogger<DeliveryDispatcher> logger)
    {
        _deliveries = deliveries;
        _transport = transport;
        _protector = protector;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _worker = worker;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Claims and processes one batch. Returns how many deliveries were attempted.</summary>
    public async Task<int> DispatchOnceAsync(CancellationToken cancellationToken)
    {
        var claimed = await _deliveries.ClaimDueAsync(
            _worker.WorkerId,
            _options.BatchSize,
            _options.LeaseDuration,
            _clock.UtcNow,
            cancellationToken);

        if (claimed.Count == 0)
        {
            return 0;
        }

        _logger.LogDebug("Worker {WorkerId} claimed {Count} deliveries", _worker.WorkerId, claimed.Count);

        var processed = 0;
        foreach (var deliveryId in claimed)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                if (await ProcessAsync(deliveryId, cancellationToken))
                {
                    processed++;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // The delivery stays InFlight until its lease expires, then another cycle
                // picks it up. Losing one attempt is better than losing the whole batch.
                _logger.LogError(exception, "Processing delivery {DeliveryId} threw", deliveryId);
            }
        }

        return processed;
    }

    public async Task<bool> ProcessAsync(Guid deliveryId, CancellationToken cancellationToken)
    {
        var delivery = await _deliveries.GetForProcessingAsync(deliveryId, cancellationToken);
        if (delivery is null || delivery.Event is null)
        {
            return false;
        }

        var startedAt = _clock.UtcNow;
        var endpoint = delivery.Endpoint;

        if (endpoint is null || !endpoint.IsActive)
        {
            delivery.Abandon(startedAt, "endpoint is missing or inactive");
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return false;
        }

        string currentSecret;
        string? previousSecret = null;

        try
        {
            currentSecret = _protector.Unprotect(endpoint.SecretCipher);
            if (endpoint.IsPreviousSecretUsable(startedAt))
            {
                previousSecret = _protector.Unprotect(endpoint.PreviousSecretCipher!);
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Secret for endpoint {EndpointId} could not be read", endpoint.Id);
            delivery.Abandon(startedAt, "signing secret could not be decrypted with the configured key");
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return false;
        }

        var timestamp = new DateTimeOffset(startedAt, TimeSpan.Zero).ToUnixTimeSeconds();
        var body = delivery.Event.Payload;
        var signature = WebhookSigner.BuildHeader(delivery.EventId, timestamp, body, currentSecret, previousSecret);
        var attemptNumber = delivery.AttemptCount;

        var request = new TransportRequest(
            endpoint.Url,
            body,
            delivery.EventId,
            delivery.Event.Type,
            delivery.Id,
            attemptNumber,
            timestamp,
            signature);

        TransportResult result;
        try
        {
            result = await _transport.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            result = new TransportResult(AttemptOutcome.NetworkError, null, 0, null, exception.Message);
        }

        var completedAt = _clock.UtcNow;

        var attempt = new DeliveryAttempt
        {
            DeliveryId = delivery.Id,
            AttemptNumber = attemptNumber,
            StartedAt = startedAt,
            CompletedAt = completedAt,
            StatusCode = result.StatusCode,
            LatencyMs = result.LatencyMs,
            ResponseSnippet = Truncate(result.ResponseSnippet),
            Error = result.Error,
            Outcome = result.Outcome,
            SignatureTimestamp = timestamp,
            LeaseOwner = _worker.WorkerId,
            CreatedAt = completedAt,
            UpdatedAt = completedAt
        };

        await _deliveries.AddAttemptAsync(attempt, cancellationToken);

        if (result.IsSuccess)
        {
            delivery.RecordSuccess(completedAt, result.StatusCode);
        }
        else
        {
            var nextAttemptAt = delivery.ComputeNextAttempt(attemptNumber, _options.Backoff, completedAt);
            delivery.RecordFailure(completedAt, Describe(result), result.StatusCode, nextAttemptAt);

            if (delivery.Status == DeliveryStatus.DeadLettered)
            {
                _logger.LogWarning(
                    "Delivery {DeliveryId} to {Url} exhausted {Attempts} attempts and is now dead lettered",
                    delivery.Id,
                    endpoint.Url,
                    delivery.AttemptCount);
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }

    private string? Truncate(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var limit = _options.ResponseSnippetLength;
        return value.Length <= limit ? value : value[..limit];
    }

    private static string Describe(TransportResult result) => result.Outcome switch
    {
        AttemptOutcome.HttpError => $"HTTP {(result.StatusCode?.ToString() ?? "?")} from subscriber",
        AttemptOutcome.Timeout => "request timed out",
        AttemptOutcome.NetworkError => result.Error ?? "network error",
        _ => result.Error ?? "delivery failed"
    };
}
