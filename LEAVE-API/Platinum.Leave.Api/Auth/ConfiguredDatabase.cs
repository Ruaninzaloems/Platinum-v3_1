using System.Data.Common;
using Platinum.Leave.Infrastructure.Persistence;

namespace Platinum.Leave.Api.Auth;

/// <summary>
/// The database name from the configured connection string, shown in small print on the login page so it is clear
/// which EMS database a site points at. It is read from configuration, not from a connection, so it shows even when
/// the database cannot be reached.
/// </summary>
internal sealed class ConfiguredDatabase(IConfiguration configuration)
{
    private readonly Lazy<string?> name = new(() => Parse(configuration.GetConnectionString(DatabaseOptions.ConnectionStringName)));

    public string? Name => name.Value;

    internal static string? Parse(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        try
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
            foreach (var key in new[] { "Initial Catalog", "Database" })
            {
                if (builder.TryGetValue(key, out var value) && value?.ToString() is { Length: > 0 } database)
                {
                    return database.Trim();
                }
            }
        }
        catch (ArgumentException)
        {
            // Malformed connection string: show nothing rather than fail the login page.
        }

        return null;
    }
}
