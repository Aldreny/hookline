using Hookline.Application.Abstractions;

namespace Hookline.Infrastructure.Time;

public sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}
