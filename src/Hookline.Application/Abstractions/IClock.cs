namespace Hookline.Application.Abstractions;

/// <summary>Wall clock, injected so retry and replay behaviour is testable.</summary>
public interface IClock
{
    DateTime UtcNow { get; }
}
