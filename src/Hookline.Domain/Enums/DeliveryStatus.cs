namespace Hookline.Domain.Enums;

/// <summary>
/// Lifecycle of one delivery attempt series. A delivery is created Pending when an
/// event fans out to an endpoint and only leaves the queue through Succeeded or DeadLettered.
/// </summary>
public enum DeliveryStatus
{
    Pending = 0,
    InFlight = 1,
    Succeeded = 2,
    DeadLettered = 3
}
