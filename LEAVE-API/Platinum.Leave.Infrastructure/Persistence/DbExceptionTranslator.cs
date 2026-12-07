using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platinum.Leave.Application.Abstractions;

namespace Platinum.Leave.Infrastructure.Persistence;

/// <summary>
/// Turns provider-specific save failures into the provider-neutral exceptions the application handles.
/// </summary>
internal static partial class DbExceptionTranslator
{
    private const int SqlServerDuplicateKeyRow = 2601;
    private const int SqlServerUniqueConstraint = 2627;
    private const string PostgresUniqueViolation = "23505";

    public static async Task SaveChangesAsync(DbContext dbContext, CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new ConcurrencyConflictException("The row was changed or deleted since it was read.", exception);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, out var constraintName))
        {
            throw new UniqueConstraintViolationException(constraintName, "A unique index rejected the change.", exception);
        }
    }

    /// <summary>
    /// Runs a set-based statement (ExecuteUpdate/ExecuteDelete). Those raise the provider's exception directly, not a
    /// DbUpdateException, so unique violations are translated here.
    /// </summary>
    public static async Task<int> RunAsync(Func<Task<int>> statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        try
        {
            return await statement();
        }
        catch (Exception exception) when (IsUniqueViolation(exception, out var constraintName))
        {
            throw new UniqueConstraintViolationException(constraintName, "A unique index rejected the change.", exception);
        }
    }

    internal static bool IsUniqueViolation(DbUpdateException exception, out string? constraintName) =>
        IsUniqueViolation(exception.InnerException, out constraintName);

    private static bool IsUniqueViolation(Exception? exception, out string? constraintName)
    {
        switch (exception)
        {
            case SqlException sql when sql.Number is SqlServerDuplicateKeyRow or SqlServerUniqueConstraint:
                var match = SqlServerConstraintName().Match(sql.Message);
                constraintName = match.Success ? match.Groups["name"].Value : null;
                return true;
            case PostgresException postgres when postgres.SqlState == PostgresUniqueViolation:
                constraintName = postgres.ConstraintName;
                return true;
            default:
                constraintName = null;
                return false;
        }
    }

    // 2601: "... with unique index 'UX_Name'. ..."; 2627: "Violation of UNIQUE KEY constraint 'UQ_Name'. ..."
    [GeneratedRegex(@"(?:unique index|constraint) '(?<name>[^']+)'", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SqlServerConstraintName();
}
