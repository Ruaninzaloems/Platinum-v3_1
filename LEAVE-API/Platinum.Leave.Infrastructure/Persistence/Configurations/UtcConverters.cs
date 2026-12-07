using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Platinum.Leave.Infrastructure.Persistence.Configurations;

/// <summary>Audit timestamps written by this app are UTC; restore the Kind on read so JSON carries the offset.</summary>
internal static class UtcConverters
{
    public static readonly ValueConverter<DateTime, DateTime> Required =
        new(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

    public static readonly ValueConverter<DateTime?, DateTime?> Optional =
        new(value => value, value => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : value);
}
