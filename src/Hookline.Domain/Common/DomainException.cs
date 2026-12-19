namespace Hookline.Domain.Common;

/// <summary>
/// Base type for failures that are part of the business contract rather than a bug.
/// The API layer maps these to HTTP status codes in one place.
/// </summary>
public abstract class DomainException : Exception
{
    protected DomainException(string message) : base(message)
    {
    }
}

public sealed class NotFoundException : DomainException
{
    public NotFoundException(string message) : base(message)
    {
    }
}

public sealed class ConflictException : DomainException
{
    public ConflictException(string message) : base(message)
    {
    }
}

public sealed class ValidationException : DomainException
{
    public ValidationException(string message) : base(message)
    {
    }
}
