using Microsoft.EntityFrameworkCore;

namespace Platinum.Leave.Infrastructure.Persistence;

/// <summary>
/// The single place where the EF Core database provider is chosen.
/// Platinum Leave does not use EF migrations; the schema is owned by the EMS deployment process.
/// </summary>
public static class DatabaseProviderConfigurator
{
    public static DbContextOptionsBuilder Configure(
        DbContextOptionsBuilder builder,
        DatabaseOptions options,
        string connectionString)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        return options.Provider switch
        {
            DatabaseProvider.SqlServer => builder.UseSqlServer(
                connectionString,
                sql => sql.CommandTimeout(options.CommandTimeoutSeconds)),
            DatabaseProvider.PostgreSql => builder.UseNpgsql(
                connectionString,
                npgsql => npgsql.CommandTimeout(options.CommandTimeoutSeconds)),
            _ => throw new InvalidOperationException($"Unsupported database provider '{options.Provider}'."),
        };
    }
}
