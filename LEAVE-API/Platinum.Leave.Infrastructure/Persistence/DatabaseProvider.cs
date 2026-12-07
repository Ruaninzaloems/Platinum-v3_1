namespace Platinum.Leave.Infrastructure.Persistence;

public enum DatabaseProvider
{
    SqlServer,

    /// <summary>
    /// Kept wired up to preserve portability. Not supported for deployment until the
    /// Platinum database is migrated to PostgreSQL.
    /// </summary>
    PostgreSql,
}
