using System.Collections.Concurrent;

namespace Hookline.Api.Demo;

/// <summary>What the demo subscriber saw, kept in memory so the page can show the receiver's side.</summary>
public sealed record SinkObservation(
    Guid DeliveryId,
    int Attempt,
    int StatusCode,
    bool SignatureVerified,
    string Reason,
    string Signature,
    DateTime At);

/// <summary>
/// Counters and observations for the demo sink. Deliberately in memory: this is a demo, the
/// delivery itself is durable, and a restart only means the simulated subscriber forgets how
/// many times it has failed, which is exactly what a real fresh process would do.
/// </summary>
public sealed class DemoSinkState
{
    private readonly ConcurrentDictionary<Guid, int> _attempts = new();
    private readonly ConcurrentDictionary<Guid, List<SinkObservation>> _observations = new();

    public int NextAttempt(Guid deliveryId) => _attempts.AddOrUpdate(deliveryId, 1, (_, current) => current + 1);

    public void Record(SinkObservation observation)
    {
        var list = _observations.GetOrAdd(observation.DeliveryId, _ => new List<SinkObservation>());
        lock (list)
        {
            list.Add(observation);
        }
    }

    public IReadOnlyList<SinkObservation> For(Guid deliveryId)
    {
        if (!_observations.TryGetValue(deliveryId, out var list))
        {
            return Array.Empty<SinkObservation>();
        }

        lock (list)
        {
            return list.ToArray();
        }
    }
}
