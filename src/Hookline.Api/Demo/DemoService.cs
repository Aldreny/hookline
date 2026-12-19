using System.Text.Json;
using Hookline.Application.Abstractions;
using Hookline.Application.Contracts;
using Hookline.Application.Deliveries;
using Hookline.Application.Endpoints;
using Hookline.Application.Events;
using Hookline.Application.Options;
using Hookline.Domain.Entities;
using Microsoft.Extensions.Options;

namespace Hookline.Api.Demo;

public sealed record DemoScenario(string Key, string EventType, string EndpointName, string Label, string Description);

public sealed record DemoFireResult(Guid EventId, string Scenario);

public sealed record DemoScheduleStep(int Attempt, int DelaySeconds);

public sealed record DemoStateDto(
    EventDto Event,
    IReadOnlyList<DeliveryDto> Deliveries,
    IReadOnlyList<DemoScheduleStep> Schedule,
    IReadOnlyDictionary<string, IReadOnlyList<SinkObservation>> Sink,
    DateTime ServerNow,
    string Scenario,
    int AttemptsAllowed);

/// <summary>
/// The demo scenarios. Each one is a real endpoint with a real secret, subscribed to its own
/// event type, pointing at this app's own sink. Firing a scenario is an ordinary ingest: nothing
/// in the delivery path knows the demo exists.
/// </summary>
public sealed class DemoService
{
    public const string Healthy = "healthy";
    public const string Flaky = "flaky";
    public const string Broken = "broken";

    private static readonly SemaphoreSlim SetupGate = new(1, 1);

    private static readonly DemoScenario[] Scenarios =
    {
        new(Healthy, "demo.healthy", "Demo · healthy subscriber", "Deliver", "Accepted on the first attempt."),
        new(Flaky, "demo.flaky", "Demo · flaky subscriber", "Retry, then succeed", "Rejects the first attempts with HTTP 500, then accepts."),
        new(Broken, "demo.broken", "Demo · dead letter subscriber", "Fail to dead letter", "Keeps failing until the attempts run out, then replay it.")
    };

    private readonly IngestEventService _ingest;
    private readonly EndpointService _endpoints;
    private readonly IEndpointRepository _endpointRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ISecretProtector _protector;
    private readonly IClock _clock;
    private readonly DeliveryQueryService _queries;
    private readonly DeliveryOptions _delivery;
    private readonly DemoOptions _demo;
    private readonly DemoSinkState _sinkState;

    public DemoService(
        IngestEventService ingest,
        EndpointService endpoints,
        IEndpointRepository endpointRepository,
        IUnitOfWork unitOfWork,
        ISecretProtector protector,
        IClock clock,
        DeliveryQueryService queries,
        IOptions<DeliveryOptions> delivery,
        IOptions<DemoOptions> demo,
        DemoSinkState sinkState)
    {
        _ingest = ingest;
        _endpoints = endpoints;
        _endpointRepository = endpointRepository;
        _unitOfWork = unitOfWork;
        _protector = protector;
        _clock = clock;
        _queries = queries;
        _delivery = delivery.Value;
        _demo = demo.Value;
        _sinkState = sinkState;
    }

    public static IReadOnlyList<DemoScenario> AvailableScenarios => Scenarios;

    public static DemoScenario? Find(string? scenario) =>
        Scenarios.FirstOrDefault(s => string.Equals(s.Key, scenario, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Creates the demo subscribers if they are missing and keeps their URLs pointing at whatever
    /// host is serving the page, so the demo works on localhost, on Railway, and behind a proxy.
    /// </summary>
    public async Task EnsureEndpointsAsync(string baseUrl, CancellationToken cancellationToken)
    {
        await SetupGate.WaitAsync(cancellationToken);
        try
        {
            var existing = await _endpointRepository.ListAsync(cancellationToken);

            foreach (var scenario in Scenarios)
            {
                var url = $"{baseUrl.TrimEnd('/')}/demo/sink/{scenario.Key}";
                var endpoint = existing.FirstOrDefault(e => e.Name == scenario.EndpointName);

                if (endpoint is null)
                {
                    await _endpoints.CreateAsync(
                        new CreateEndpointRequest(
                            scenario.EndpointName,
                            url,
                            scenario.EventType,
                            _delivery.Backoff.MaxAttempts),
                        cancellationToken);
                    continue;
                }

                if (!string.Equals(endpoint.Url, url, StringComparison.Ordinal) && Uri.TryCreate(url, UriKind.Absolute, out _))
                {
                    await _endpoints.UpdateAsync(
                        endpoint.Id,
                        new UpdateEndpointRequest(endpoint.Name, url, scenario.EventType),
                        cancellationToken);
                }
            }
        }
        finally
        {
            SetupGate.Release();
        }
    }

    public async Task<DemoFireResult> FireAsync(string scenarioKey, string baseUrl, CancellationToken cancellationToken)
    {
        var scenario = Find(scenarioKey)
            ?? throw new Hookline.Domain.Common.ValidationException($"Unknown scenario '{scenarioKey}'. Use healthy, flaky or broken.");

        await EnsureEndpointsAsync(baseUrl, cancellationToken);

        var payload = JsonSerializer.Serialize(new
        {
            id = Guid.NewGuid().ToString("N"),
            scenario = scenario.Key,
            message = "Demo event fired from the public page",
            amount = 4900,
            currency = "EGP",
            firedAt = _clock.UtcNow
        });

        var outcome = await _ingest.IngestAsync(
            new IngestEventCommand(scenario.EventType, payload, $"demo-{scenario.Key}-{Guid.NewGuid():N}"),
            cancellationToken);

        return new DemoFireResult(outcome.Event.Id, scenario.Key);
    }

    public async Task<DemoStateDto> GetStateAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var detail = await _queries.GetEventAsync(eventId, cancellationToken);
        var scenario = detail.Event.Type.Replace("demo.", string.Empty, StringComparison.Ordinal);

        var schedule = BuildSchedule();

        var sink = detail.Deliveries.ToDictionary(
            d => d.Id.ToString(),
            d => _sinkState.For(d.Id));

        return new DemoStateDto(
            detail.Event,
            detail.Deliveries,
            schedule,
            sink,
            _clock.UtcNow,
            scenario,
            _delivery.Backoff.MaxAttempts);
    }

    private IReadOnlyList<DemoScheduleStep> BuildSchedule()
    {
        var steps = new List<DemoScheduleStep>();
        for (var attempt = 1; attempt < _delivery.Backoff.MaxAttempts; attempt++)
        {
            var delay = Hookline.Domain.Policies.BackoffPolicy.DelayFor(attempt, _delivery.Backoff);
            steps.Add(new DemoScheduleStep(attempt, (int)Math.Round(delay.TotalSeconds)));
        }

        return steps;
    }
}
