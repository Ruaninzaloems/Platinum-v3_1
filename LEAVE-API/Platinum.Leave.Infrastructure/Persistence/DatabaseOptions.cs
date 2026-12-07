using System.ComponentModel.DataAnnotations;

namespace Platinum.Leave.Infrastructure.Persistence;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";
    public const string ConnectionStringName = "Platinum";

    public DatabaseProvider Provider { get; set; } = DatabaseProvider.SqlServer;

    [Range(1, 600)]
    public int CommandTimeoutSeconds { get; set; } = 30;
}
