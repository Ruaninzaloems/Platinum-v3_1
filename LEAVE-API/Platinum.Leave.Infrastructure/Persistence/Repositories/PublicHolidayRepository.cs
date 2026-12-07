using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.PublicHolidays;
using Platinum.Leave.Domain.Configuration.PublicHolidays;

namespace Platinum.Leave.Infrastructure.Persistence.Repositories;

/// <summary>
/// dbo.Const_Holiday and dbo.Leave_PublicHolidayHistory. V2 saves are serialised with a transaction-owned
/// sp_getapplock; updates are conditional on the version read, so writes made outside V2 (which do not take the lock)
/// are detected rather than overwritten.
/// </summary>
internal sealed class PublicHolidayRepository(
    PlatinumLeaveDbContext dbContext,
    int lockTimeoutMilliseconds = PublicHolidayRepository.DefaultLockTimeoutMilliseconds) : IPublicHolidayRepository
{
    public const string LockResource = "Platinum.Leave.PublicHolidays";
    public const int DefaultLockTimeoutMilliseconds = 15_000;

    public async Task<IReadOnlyList<PublicHoliday>> GetAllAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<PublicHoliday>().AsNoTracking().OrderBy(holiday => holiday.Id).ToListAsync(cancellationToken);

    public Task<PublicHoliday?> GetAsync(int id, CancellationToken cancellationToken) =>
        dbContext.Set<PublicHoliday>().AsNoTracking().FirstOrDefaultAsync(holiday => holiday.Id == id, cancellationToken);

    public async Task<IReadOnlyList<PublicHolidayHistory>> GetHistoryAsync(int holidayId, CancellationToken cancellationToken) =>
        await dbContext.Set<PublicHolidayHistory>()
            .AsNoTracking()
            .Where(history => history.HolidayId == holidayId)
            .OrderBy(history => history.ChangedDate)
            .ThenBy(history => history.Id)
            .ToListAsync(cancellationToken);

    public async Task<OperationResult<T>> ExecuteLockedAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(work);

        // Join a transaction the caller already started (e.g. a test that rolls everything back); the lock is then
        // owned by that transaction.
        if (dbContext.Database.CurrentTransaction is not null)
        {
            await AcquireLockAsync(cancellationToken);
            return await work();
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await AcquireLockAsync(cancellationToken);
        var result = await work();
        if (result.Status == OperationStatus.Succeeded)
        {
            await transaction.CommitAsync(cancellationToken);
        }
        else
        {
            await transaction.RollbackAsync(cancellationToken);
        }

        return result;
    }

    public async Task InsertAsync(PublicHoliday holiday, CancellationToken cancellationToken)
    {
        dbContext.Set<PublicHoliday>().Add(holiday);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<bool> TryUpdateAsync(PublicHoliday updated, PublicHoliday expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updated);
        ArgumentNullException.ThrowIfNull(expected);

        var rows = dbContext.Set<PublicHoliday>().Where(holiday => holiday.Id == expected.Id);
        if (expected.DateModified is DateTime modified)
        {
            rows = rows.Where(holiday => holiday.DateModified == modified);
        }
        else
        {
            var captured = expected.DateCaptured;
            rows = rows.Where(holiday => holiday.DateModified == null && holiday.DateCaptured == captured);
        }

        var affected = await rows.ExecuteUpdateAsync(set => set
            .SetProperty(holiday => holiday.Description, updated.Description)
            .SetProperty(holiday => holiday.HolidayDate, updated.HolidayDate)
            .SetProperty(holiday => holiday.Enabled, updated.Enabled)
            .SetProperty(holiday => holiday.DateModified, updated.DateModified)
            .SetProperty(holiday => holiday.ModifierId, updated.ModifierId)
            .SetProperty(holiday => holiday.TaxYear, updated.TaxYear)
            .SetProperty(holiday => holiday.CalendarYearFrom, updated.CalendarYearFrom)
            .SetProperty(holiday => holiday.CalendarYearTo, updated.CalendarYearTo),
            cancellationToken);
        return affected == 1;
    }

    /// <summary>One save per row so identity values follow insertion order (Baseline before the change it precedes).</summary>
    public async Task AddHistoryAsync(IReadOnlyList<PublicHolidayHistory> history, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(history);
        foreach (var row in history)
        {
            dbContext.Set<PublicHolidayHistory>().Add(row);
            await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
        }
    }

    /// <summary>
    /// Takes the exclusive, transaction-owned application lock. sp_getapplock returns 0 (granted) or 1 (granted after
    /// waiting); negative values mean it was not granted: -1 timeout, -2 cancelled, -3 deadlock victim, -999 error.
    /// </summary>
    private async Task AcquireLockAsync(CancellationToken cancellationToken)
    {
        var transaction = dbContext.Database.CurrentTransaction
            ?? throw new InvalidOperationException("The public holiday lock must be taken inside a transaction.");

        var connection = dbContext.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText =
            "DECLARE @result int; " +
            "EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = @timeout; " +
            "SELECT @result;";
        AddParameter(command, "@resource", LockResource, DbType.String);
        AddParameter(command, "@timeout", lockTimeoutMilliseconds, DbType.Int32);

        var value = await command.ExecuteScalarAsync(cancellationToken);
        var result = Convert.ToInt32(value, CultureInfo.InvariantCulture);
        if (result < 0)
        {
            throw new ConfigurationLockUnavailableException(LockResource, result, $"The public holiday save lock was not granted ({Describe(result)}).");
        }
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value, DbType type)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        parameter.DbType = type;
        command.Parameters.Add(parameter);
    }

    private static string Describe(int result) => result switch
    {
        -1 => "timed out",
        -2 => "cancelled",
        -3 => "chosen as deadlock victim",
        -999 => "parameter or other error",
        _ => $"result {result.ToString(CultureInfo.InvariantCulture)}",
    };
}
