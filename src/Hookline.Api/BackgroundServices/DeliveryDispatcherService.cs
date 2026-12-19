using Hookline.Application.Deliveries;
using Hookline.Application.Endpoints;
using Hookline.Application.Options;
using Microsoft.Extensions.Options;

namespace Hookline.Api.BackgroundServices;

/// <summary>
/// The dispatcher, as a hosted service in the same process as the API. On the free Railway plan
/// a second service would double the memory footprint for no benefit, and a background service
/// keeps the deployment a single artefact. Scaling out later means running this same image with
/// the HTTP side idle: the claim statement already makes multiple workers safe.
/// </summary>
public sealed class DeliveryDispatcherService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly DeliveryOptions _delivery;
    private readonly DispatcherOptions _dispatcher;
    private readonly ILogger<DeliveryDispatcherService> _logger;

    private int _cyclesSinceRotationSweep;

    public DeliveryDispatcherService(
        IServiceScopeFactory scopeFactory,
        IOptions<DeliveryOptions> delivery,
        IOptions<DispatcherOptions> dispatcher,
        ILogger<DeliveryDispatcherService> logger)
    {
        _scopeFactory = scopeFactory;
        _delivery = delivery.Value;
        _dispatcher = dispatcher.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_dispatcher.Enabled)
        {
            _logger.LogInformation("Dispatcher is disabled by configuration; deliveries will stay queued");
            return;
        }

        _logger.LogInformation(
            "Dispatcher started: poll every {Interval}, batch {Batch}, lease {Lease}",
            _delivery.PollInterval,
            _delivery.BatchSize,
            _delivery.LeaseDuration);

        while (!stoppingToken.IsCancellationRequested)
        {
            var processed = 0;

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dispatcher = scope.ServiceProvider.GetRequiredService<DeliveryDispatcher>();
                processed = await dispatcher.DispatchOnceAsync(stoppingToken);

                // Cheap maintenance on a slow cadence: drop rotated secrets whose window closed.
                if (++_cyclesSinceRotationSweep >= 60)
                {
                    _cyclesSinceRotationSweep = 0;
                    var endpoints = scope.ServiceProvider.GetRequiredService<EndpointService>();
                    var cleared = await endpoints.ClearExpiredRotationsAsync(50, stoppingToken);
                    if (cleared > 0)
                    {
                        _logger.LogInformation("Cleared expired previous secrets on {Count} endpoints", cleared);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Dispatch cycle failed; retrying after {Interval}", _delivery.PollInterval);
            }

            if (processed == 0)
            {
                try
                {
                    await Task.Delay(_delivery.PollInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        _logger.LogInformation("Dispatcher stopped");
    }
}
