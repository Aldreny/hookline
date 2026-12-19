using Hookline.Application.Abstractions;
using Hookline.Application.Common;
using Hookline.Application.Contracts;
using Hookline.Application.Options;
using Hookline.Domain.Common;
using Hookline.Domain.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hookline.Application.Endpoints;

/// <summary>
/// Managing subscribers. Creating one or rotating its secret is the only moment the plaintext
/// secret leaves the system, which is why both methods return it and nothing else does.
/// </summary>
public sealed class EndpointService
{
    private readonly IEndpointRepository _endpoints;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ISecretProtector _protector;
    private readonly IClock _clock;
    private readonly DeliveryOptions _options;
    private readonly ILogger<EndpointService> _logger;

    public EndpointService(
        IEndpointRepository endpoints,
        IUnitOfWork unitOfWork,
        ISecretProtector protector,
        IClock clock,
        IOptions<DeliveryOptions> options,
        ILogger<EndpointService> logger)
    {
        _endpoints = endpoints;
        _unitOfWork = unitOfWork;
        _protector = protector;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<(WebhookEndpoint Endpoint, string Secret)> CreateAsync(CreateEndpointRequest request, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var secret = SecretGenerator.NewSecret();
        var endpoint = WebhookEndpoint.Create(
            request.Name,
            request.Url,
            request.EventTypes,
            _protector.Protect(secret),
            request.MaxAttempts ?? _options.DefaultMaxAttempts,
            now);

        endpoint.RotationWindow = _options.RotationWindow;

        await _endpoints.AddAsync(endpoint, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Created endpoint {EndpointId} ({Name})", endpoint.Id, endpoint.Name);
        return (endpoint, secret);
    }

    public Task<IReadOnlyList<WebhookEndpoint>> ListAsync(CancellationToken cancellationToken) =>
        _endpoints.ListAsync(cancellationToken);

    public async Task<WebhookEndpoint> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await _endpoints.GetByIdAsync(id, cancellationToken)
        ?? throw new NotFoundException($"Endpoint {id} was not found.");

    public async Task<(WebhookEndpoint Endpoint, string Secret)> RotateSecretAsync(Guid id, CancellationToken cancellationToken)
    {
        var endpoint = await GetAsync(id, cancellationToken);
        var now = _clock.UtcNow;
        var secret = SecretGenerator.NewSecret();

        endpoint.RotateSecret(_protector.Protect(secret), now);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Rotated secret for endpoint {EndpointId}; previous secret signs until {ExpiresAt:o}",
            endpoint.Id,
            endpoint.PreviousSecretExpiresAt);

        return (endpoint, secret);
    }

    public async Task<WebhookEndpoint> SetActiveAsync(Guid id, bool active, CancellationToken cancellationToken)
    {
        var endpoint = await GetAsync(id, cancellationToken);
        endpoint.SetActive(active, _clock.UtcNow);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return endpoint;
    }

    public async Task<WebhookEndpoint> UpdateAsync(Guid id, UpdateEndpointRequest request, CancellationToken cancellationToken)
    {
        var endpoint = await GetAsync(id, cancellationToken);
        endpoint.UpdateDetails(request.Name, request.Url, request.EventTypes, _clock.UtcNow);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return endpoint;
    }

    /// <summary>Drops previous secrets whose rotation window has closed. Returns how many endpoints changed.</summary>
    public async Task<int> ClearExpiredRotationsAsync(int limit, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var expired = await _endpoints.ListWithExpiredRotationAsync(now, limit, cancellationToken);
        if (expired.Count == 0)
        {
            return 0;
        }

        foreach (var endpoint in expired)
        {
            endpoint.ClearExpiredPreviousSecret(now);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return expired.Count;
    }
}
