namespace Hookline.Application.Common;

/// <summary>
/// Raised by the store when the unique index on (idempotency_key) rejects an insert, which is
/// how a race between two identical producer retries is resolved without a distributed lock.
/// </summary>
public sealed class DuplicateIdempotencyKeyException : Exception
{
    public DuplicateIdempotencyKeyException(string idempotencyKey)
        : base($"An event with idempotency key '{idempotencyKey}' already exists.")
    {
        IdempotencyKey = idempotencyKey;
    }

    public string IdempotencyKey { get; }
}
