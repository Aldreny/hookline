using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Hookline.Infrastructure.Persistence;

/// <summary>
/// DateTime to UTC ticks. SQLite has no date type, and ticks keep ordering, comparisons and
/// indexes exact without depending on a text format.
/// </summary>
public static class TicksConverter
{
    public static readonly ValueConverter<DateTime, long> Required =
        new(v => v.ToUniversalTime().Ticks, v => new DateTime(v, DateTimeKind.Utc));

    public static readonly ValueConverter<DateTime?, long?> Nullable =
        new(v => v.HasValue ? v.Value.ToUniversalTime().Ticks : null, v => v.HasValue ? new DateTime(v.Value, DateTimeKind.Utc) : null);

    public static readonly ValueConverter<TimeSpan, long> TimeSpan =
        new(v => v.Ticks, v => System.TimeSpan.FromTicks(v));
}
