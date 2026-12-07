using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveReasons;
using Platinum.Leave.Domain.Configuration.LeaveReasons;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Infrastructure.Persistence.Repositories;

internal sealed class LeaveReasonRepository(PlatinumLeaveDbContext dbContext) : ILeaveReasonRepository
{
    public async Task<IReadOnlyList<LeaveReason>> GetAllAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveReason>().AsNoTracking().OrderBy(reason => reason.Description).ToListAsync(cancellationToken);

    public Task<LeaveReason?> GetAsync(int id, CancellationToken cancellationToken) =>
        dbContext.Set<LeaveReason>().AsNoTracking().FirstOrDefaultAsync(reason => reason.Id == id, cancellationToken);

    /// <summary>
    /// SQL "=" in the column's case-insensitive collation ignores case and trailing spaces; stored and searched values
    /// are both trimmed, so this matches exactly what UX_Leave_Reason_LeaveType_Description would reject.
    /// </summary>
    public Task<LeaveReason?> FindDuplicateAsync(int leaveTypeId, string description, int? excludingId, CancellationToken cancellationToken)
    {
        var trimmed = description.Trim();
        return dbContext.Set<LeaveReason>()
            .AsNoTracking()
            .Where(reason => reason.LeaveTypeId == leaveTypeId && reason.Description == trimmed && reason.Id != excludingId)
            .OrderBy(reason => reason.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<LeaveTypeChoice>> GetLeaveTypesAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveType>()
            .AsNoTracking()
            .OrderBy(type => type.Description)
            .Select(type => new LeaveTypeChoice(type.Id, type.Description, type.StartDate, type.EndDate))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<LeaveReasonHistory>> GetHistoryAsync(int leaveReasonId, CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveReasonHistory>()
            .AsNoTracking()
            .Where(history => history.LeaveReasonId == leaveReasonId)
            .OrderBy(history => history.ChangedDate)
            .ThenBy(history => history.Id)
            .ToListAsync(cancellationToken);

    public async Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(work);

        // Join a transaction the caller already started (e.g. a test that rolls everything back).
        if (dbContext.Database.CurrentTransaction is not null)
        {
            return await work();
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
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

    public async Task InsertAsync(LeaveReason reason, CancellationToken cancellationToken)
    {
        dbContext.Set<LeaveReason>().Add(reason);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<bool> TryUpdateAsync(LeaveReason updated, LeaveReason expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updated);
        ArgumentNullException.ThrowIfNull(expected);

        var rows = dbContext.Set<LeaveReason>().Where(reason => reason.Id == expected.Id);
        if (expected.ModifiedDate is DateTime modified)
        {
            rows = rows.Where(reason => reason.ModifiedDate == modified);
        }
        else
        {
            var created = expected.CreatedDate;
            rows = rows.Where(reason => reason.ModifiedDate == null && reason.CreatedDate == created);
        }

        try
        {
            var affected = await rows.ExecuteUpdateAsync(set => set
                .SetProperty(reason => reason.Description, updated.Description)
                .SetProperty(reason => reason.Enabled, updated.Enabled)
                .SetProperty(reason => reason.ModifiedBy, updated.ModifiedBy)
                .SetProperty(reason => reason.ModifiedDate, updated.ModifiedDate),
                cancellationToken);
            return affected == 1;
        }
        catch (SqlException exception) when (exception.Number is 2601 or 2627)
        {
            var name = exception.Message.Contains(LeaveReasonService.UniqueDescriptionIndex, StringComparison.OrdinalIgnoreCase)
                ? LeaveReasonService.UniqueDescriptionIndex
                : null;
            throw new UniqueConstraintViolationException(name, "A unique index rejected the change.", exception);
        }
    }

    public async Task AddHistoryAsync(LeaveReasonHistory history, CancellationToken cancellationToken)
    {
        dbContext.Set<LeaveReasonHistory>().Add(history);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }
}
