using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Infrastructure.Persistence.Employees;

/// <summary>
/// The shared entitlement lock: an exclusive, transaction-owned sp_getapplock. sp_getapplock returns 0 (granted) or 1
/// (granted after waiting); negative values mean not granted (-1 timeout, -2 cancelled, -3 deadlock victim, -999 error).
/// </summary>
internal sealed class SqlEntitlementLock(
    PlatinumLeaveDbContext dbContext,
    int lockTimeoutMilliseconds = SqlEntitlementLock.DefaultLockTimeoutMilliseconds) : IEntitlementLock
{
    public const string Resource = "Platinum.Leave.Entitlements";
    public const int DefaultLockTimeoutMilliseconds = 15_000;

    public async Task AcquireAsync(CancellationToken cancellationToken)
    {
        var transaction = dbContext.Database.CurrentTransaction
            ?? throw new InvalidOperationException("The entitlement lock must be taken inside a transaction.");

        await using var command = dbContext.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText =
            "DECLARE @result int; " +
            "EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = @timeout; " +
            "SELECT @result;";
        command.Parameters.Add(new SqlParameter("@resource", SqlDbType.NVarChar, 255) { Value = Resource });
        command.Parameters.Add(new SqlParameter("@timeout", SqlDbType.Int) { Value = lockTimeoutMilliseconds });

        var result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        if (result < 0)
        {
            throw new ConfigurationLockUnavailableException(Resource, result,
                $"The leave entitlement lock was not granted (sp_getapplock result {result.ToString(CultureInfo.InvariantCulture)}).");
        }
    }
}

/// <summary>
/// dbo.Leave_EmployeeAssignment, Leave_EmployeeLeaveType and their history, plus the scheme- and Leave-Type-side
/// checks against them.
/// </summary>
internal sealed class EmployeeAssignmentRepository(PlatinumLeaveDbContext dbContext, IEntitlementLock entitlementLock)
    : IEmployeeAssignmentRepository, ILeaveSchemeAssignments, IEmployeeExtraRepository, ILeaveTypeExtras, IEntitlementUsers
{
    public async Task<IReadOnlyList<int>> SchemeEmployeesAsync(int schemeId, CancellationToken cancellationToken) =>
        await dbContext.Set<EmployeeLeaveAssignment>().AsNoTracking()
            .Where(a => a.LeaveSchemeId == schemeId && a.Status == AssignmentStatus.Active)
            .Select(a => a.EmployeeId)
            .Distinct()
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<int>> LeaveTypeEmployeesAsync(int leaveTypeId, CancellationToken cancellationToken)
    {
        var viaScheme = from a in dbContext.Set<EmployeeLeaveAssignment>().AsNoTracking()
                        join l in dbContext.Set<LeaveSchemeLeaveType>().AsNoTracking() on a.LeaveSchemeId equals l.LeaveSchemeId
                        where a.Status == AssignmentStatus.Active && l.LeaveTypeId == leaveTypeId
                              && l.StartDate <= a.EndDate && a.StartDate <= l.EndDate
                        select a.EmployeeId;
        var asExtra = dbContext.Set<EmployeeExtraLeaveType>().AsNoTracking()
            .Where(x => x.LeaveTypeId == leaveTypeId && (x.Status == AssignmentStatus.Active || x.Status == AssignmentStatus.Superseded))
            .Select(x => x.EmployeeId);
        return await viaScheme.Union(asExtra).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<EmployeeLeaveAssignment>> GetAssignmentsAsync(int employeeId, CancellationToken cancellationToken) =>
        await dbContext.Set<EmployeeLeaveAssignment>().AsNoTracking()
            .Where(a => a.EmployeeId == employeeId)
            .OrderBy(a => a.StartDate).ThenBy(a => a.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<EmployeeLeaveAssignmentHistory>> GetHistoryAsync(int employeeId, CancellationToken cancellationToken) =>
        await dbContext.Set<EmployeeLeaveAssignmentHistory>().AsNoTracking()
            .Where(h => h.EmployeeId == employeeId)
            .OrderBy(h => h.ChangedDate).ThenBy(h => h.Id)
            .ToListAsync(cancellationToken);

    public async Task<OperationResult<T>> ExecuteLockedAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(work);

        // Join a transaction the caller already started (e.g. a test that rolls everything back).
        if (dbContext.Database.CurrentTransaction is not null)
        {
            await entitlementLock.AcquireAsync(cancellationToken);
            return await work();
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await entitlementLock.AcquireAsync(cancellationToken);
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

    public async Task InsertAsync(EmployeeLeaveAssignment assignment, CancellationToken cancellationToken)
    {
        dbContext.Set<EmployeeLeaveAssignment>().Add(assignment);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<bool> TryUpdateAsync(EmployeeLeaveAssignment updated, EmployeeLeaveAssignment expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updated);
        ArgumentNullException.ThrowIfNull(expected);

        var rows = dbContext.Set<EmployeeLeaveAssignment>().Where(a => a.Id == expected.Id && a.EmployeeId == expected.EmployeeId);
        if (expected.ModifiedDate is DateTime modified)
        {
            rows = rows.Where(a => a.ModifiedDate == modified);
        }
        else
        {
            var created = expected.CreatedDate;
            rows = rows.Where(a => a.ModifiedDate == null && a.CreatedDate == created);
        }

        try
        {
            var affected = await rows.ExecuteUpdateAsync(set => set
                .SetProperty(a => a.LeaveSchemeId, updated.LeaveSchemeId)
                .SetProperty(a => a.StartDate, updated.StartDate)
                .SetProperty(a => a.EndDate, updated.EndDate)
                .SetProperty(a => a.Reason, updated.Reason)
                .SetProperty(a => a.Status, updated.Status)
                .SetProperty(a => a.ModifiedBy, updated.ModifiedBy)
                .SetProperty(a => a.ModifiedDate, updated.ModifiedDate),
                cancellationToken);
            return affected == 1;
        }
        catch (SqlException exception) when (exception.Number is 2601 or 2627)
        {
            throw new UniqueConstraintViolationException(null, "A unique index rejected the change.", exception);
        }
    }

    /// <summary>One save per row so identity values follow the order changes were made.</summary>
    public async Task AddHistoryAsync(EmployeeLeaveAssignmentHistory history, CancellationToken cancellationToken)
    {
        dbContext.Set<EmployeeLeaveAssignmentHistory>().Add(history);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<IReadOnlyList<EmployeeExtraLeaveType>> GetExtrasAsync(int employeeId, CancellationToken cancellationToken) =>
        await dbContext.Set<EmployeeExtraLeaveType>().AsNoTracking()
            .Where(x => x.EmployeeId == employeeId)
            .OrderBy(x => x.StartDate).ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<EmployeeExtraLeaveTypeHistory>> GetExtraHistoryAsync(int employeeId, CancellationToken cancellationToken) =>
        await dbContext.Set<EmployeeExtraLeaveTypeHistory>().AsNoTracking()
            .Where(h => h.EmployeeId == employeeId)
            .OrderBy(h => h.ChangedDate).ThenBy(h => h.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<EmployeeEntitlementRows>> GetSchemeEmployeesWithExtrasAsync(int schemeId, CancellationToken cancellationToken)
    {
        var employeeIds = await dbContext.Set<EmployeeLeaveAssignment>().AsNoTracking()
            .Where(a => a.LeaveSchemeId == schemeId && a.Status == AssignmentStatus.Active)
            .Select(a => a.EmployeeId)
            .Intersect(dbContext.Set<EmployeeExtraLeaveType>().AsNoTracking()
                .Where(x => x.Status == AssignmentStatus.Active || x.Status == AssignmentStatus.Superseded)
                .Select(x => x.EmployeeId))
            .ToListAsync(cancellationToken);
        if (employeeIds.Count == 0)
        {
            return [];
        }

        var names = await dbContext.Set<EmployeeRow>().AsNoTracking()
            .Where(e => employeeIds.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, e => $"{e.FirstName.Trim()} {e.Surname.Trim()}", cancellationToken);
        var assignments = await dbContext.Set<EmployeeLeaveAssignment>().AsNoTracking()
            .Where(a => employeeIds.Contains(a.EmployeeId))
            .ToListAsync(cancellationToken);
        var extras = await dbContext.Set<EmployeeExtraLeaveType>().AsNoTracking()
            .Where(x => employeeIds.Contains(x.EmployeeId))
            .ToListAsync(cancellationToken);

        return [.. employeeIds.Order().Select(id => new EmployeeEntitlementRows(
            id,
            names.GetValueOrDefault(id) ?? $"Employee {id.ToString(CultureInfo.InvariantCulture)}",
            [.. assignments.Where(a => a.EmployeeId == id)],
            [.. extras.Where(x => x.EmployeeId == id)]))];
    }

    public async Task InsertExtraAsync(EmployeeExtraLeaveType extra, CancellationToken cancellationToken)
    {
        dbContext.Set<EmployeeExtraLeaveType>().Add(extra);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<bool> TryUpdateExtraAsync(EmployeeExtraLeaveType updated, EmployeeExtraLeaveType expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updated);
        ArgumentNullException.ThrowIfNull(expected);

        var rows = dbContext.Set<EmployeeExtraLeaveType>().Where(x => x.Id == expected.Id && x.EmployeeId == expected.EmployeeId);
        if (expected.ModifiedDate is DateTime modified)
        {
            rows = rows.Where(x => x.ModifiedDate == modified);
        }
        else
        {
            var created = expected.CreatedDate;
            rows = rows.Where(x => x.ModifiedDate == null && x.CreatedDate == created);
        }

        try
        {
            var affected = await rows.ExecuteUpdateAsync(set => set
                .SetProperty(x => x.StartDate, updated.StartDate)
                .SetProperty(x => x.EndDate, updated.EndDate)
                .SetProperty(x => x.Reason, updated.Reason)
                .SetProperty(x => x.Status, updated.Status)
                .SetProperty(x => x.SupersededBySchemeLinkId, updated.SupersededBySchemeLinkId)
                .SetProperty(x => x.ModifiedBy, updated.ModifiedBy)
                .SetProperty(x => x.ModifiedDate, updated.ModifiedDate),
                cancellationToken);
            return affected == 1;
        }
        catch (SqlException exception) when (exception.Number is 2601 or 2627)
        {
            throw new UniqueConstraintViolationException(null, "A unique index rejected the change.", exception);
        }
    }

    public async Task AddExtraHistoryAsync(EmployeeExtraLeaveTypeHistory history, CancellationToken cancellationToken)
    {
        dbContext.Set<EmployeeExtraLeaveTypeHistory>().Add(history);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    async Task<IReadOnlyList<FieldError>> ILeaveTypeExtras.ConflictsAsync(
        int leaveTypeId,
        DateOnly startDate,
        DateOnly endDate,
        int? applicableGenderId,
        CancellationToken cancellationToken)
    {
        var active = await (from x in dbContext.Set<EmployeeExtraLeaveType>().AsNoTracking()
                            join e in dbContext.Set<EmployeeRow>().AsNoTracking() on x.EmployeeId equals e.Id
                            where x.LeaveTypeId == leaveTypeId && x.Status == AssignmentStatus.Active
                            orderby e.Surname, e.FirstName
                            select new { e.FirstName, e.Surname, e.GenderId, x.StartDate, x.EndDate })
            .ToListAsync(cancellationToken);

        var errors = new List<FieldError>();
        var outside = active.Where(x => x.StartDate < startDate || x.EndDate > endDate).ToList();
        if (outside.Count > 0)
        {
            errors.Add(new(outside.Any(x => x.StartDate < startDate) ? "StartDate" : "EndDate",
                $"{outside.Count.ToString(CultureInfo.InvariantCulture)} employee additional Leave Type(s) would fall outside the Leave Type's dates " +
                $"({Names(outside.Select(x => $"{x.FirstName} {x.Surname}"))}). End or cancel those first."));
        }

        var otherGender = applicableGenderId is int gender ? active.Where(x => x.GenderId != gender).ToList() : [];
        if (otherGender.Count > 0)
        {
            errors.Add(new("ApplicableGenderId",
                $"{otherGender.Count.ToString(CultureInfo.InvariantCulture)} employee(s) of another gender have this as an active additional Leave Type " +
                $"({Names(otherGender.Select(x => $"{x.FirstName} {x.Surname}"))}). Cancel those first."));
        }

        return errors;
    }

    public async Task<IReadOnlyList<FieldError>> ConflictsAsync(
        int schemeId,
        DateOnly newStartDate,
        DateOnly newEndDate,
        int previousConditionOfServiceId,
        int newConditionOfServiceId,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var assigned = await (from a in dbContext.Set<EmployeeLeaveAssignment>().AsNoTracking()
                              join e in dbContext.Set<EmployeeRow>().AsNoTracking() on a.EmployeeId equals e.Id
                              where a.LeaveSchemeId == schemeId && a.Status == AssignmentStatus.Active
                              orderby e.Surname, e.FirstName
                              select new { e.FirstName, e.Surname, a.StartDate, a.EndDate })
            .ToListAsync(cancellationToken);

        var errors = new List<FieldError>();
        var outside = assigned.Where(a => a.StartDate < newStartDate || a.EndDate > newEndDate).ToList();
        if (outside.Count > 0)
        {
            errors.Add(new(nameof(LeaveSchemeDetails.EndDate),
                $"{outside.Count.ToString(CultureInfo.InvariantCulture)} employee assignment(s) would fall outside the scheme's dates " +
                $"({Names(outside.Select(a => $"{a.FirstName} {a.Surname}"))}). Change or end those assignments first."));
        }

        var currentOrFuture = assigned.Where(a => a.EndDate >= today).ToList();
        if (newConditionOfServiceId != previousConditionOfServiceId && currentOrFuture.Count > 0)
        {
            errors.Add(new(nameof(LeaveSchemeDetails.ConditionOfServiceId),
                $"The Condition of Service cannot change while {currentOrFuture.Count.ToString(CultureInfo.InvariantCulture)} employee(s) are assigned " +
                $"now or in future ({Names(currentOrFuture.Select(a => $"{a.FirstName} {a.Surname}"))})."));
        }

        return errors;
    }

    private static string Names(IEnumerable<string> names)
    {
        var list = names.Select(n => n.Trim()).Distinct().ToList();
        return list.Count <= 5 ? string.Join(", ", list) : $"{string.Join(", ", list.Take(5))} and {(list.Count - 5).ToString(CultureInfo.InvariantCulture)} more";
    }
}
