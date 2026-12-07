using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveDays;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.Ledger;
using Platinum.Leave.Infrastructure.Persistence.Employees;
using Platinum.Leave.Infrastructure.Persistence.Lookups;

namespace Platinum.Leave.Infrastructure.Persistence.LeaveRequests;

internal sealed class LeaveRequestRepository(PlatinumLeaveDbContext dbContext) : ILeaveRequestRepository
{
    public Task<LeaveRequest?> GetAsync(int id, CancellationToken cancellationToken) =>
        dbContext.Set<LeaveRequest>()
            .AsNoTracking()
            .Include(request => request.Days.OrderBy(day => day.LeaveDate))
            .FirstOrDefaultAsync(request => request.Id == id, cancellationToken);

    public async Task<IReadOnlyList<LeaveRequestSummary>> SearchAsync(LeaveRequestSearch search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        var requests = dbContext.Set<LeaveRequest>().AsNoTracking();
        if (search.EmployeeId is int employeeId)
        {
            requests = requests.Where(request => request.EmployeeId == employeeId);
        }

        if (search.EmployeeIds is { } employeeIds)
        {
            requests = requests.Where(request => employeeIds.Contains(request.EmployeeId));
        }

        if (search.Statuses is { Count: > 0 } statuses)
        {
            requests = requests.Where(request => statuses.Contains(request.Status));
        }

        if (search.From is DateOnly from)
        {
            requests = requests.Where(request => request.EndDate >= from);
        }

        if (search.To is DateOnly to)
        {
            requests = requests.Where(request => request.StartDate <= to);
        }

        var rows = await (
                from request in requests
                join employee in dbContext.Set<EmployeeRow>() on request.EmployeeId equals employee.Id
                join type in dbContext.Set<LeaveType>() on request.LeaveTypeId equals type.Id
                join classification in dbContext.Set<LeaveClassificationRow>() on type.LeaveClassificationId equals classification.Id into classifications
                from classification in classifications.DefaultIfEmpty()
                orderby request.StartDate descending, request.Id descending
                select new
                {
                    request.Id,
                    request.EmployeeId,
                    employee.EmpCode,
                    employee.FirstName,
                    employee.Surname,
                    request.LeaveTypeId,
                    LeaveType = type.Description,
                    LeaveTypeColor = classification == null ? null : classification.Color,
                    request.Source,
                    request.Status,
                    request.StartDate,
                    request.EndDate,
                    request.TotalUnits,
                    request.BalanceUnit,
                    request.ManualDocumentNumber,
                    request.CreatedBy,
                    request.CreatedDate,
                    request.UploadBatchId,
                })
            .Take(1000)
            .ToListAsync(cancellationToken);

        return [.. rows.Select(row => new LeaveRequestSummary(
            row.Id,
            row.EmployeeId,
            string.IsNullOrWhiteSpace(row.EmpCode) ? null : row.EmpCode.Trim(),
            $"{row.FirstName.Trim()} {row.Surname.Trim()}",
            row.LeaveTypeId,
            row.LeaveType,
            string.IsNullOrWhiteSpace(row.LeaveTypeColor) ? null : row.LeaveTypeColor.Trim(),
            row.Source,
            row.Status,
            row.StartDate,
            row.EndDate,
            row.TotalUnits,
            row.BalanceUnit,
            row.ManualDocumentNumber,
            row.CreatedBy,
            row.CreatedDate,
            row.UploadBatchId))];
    }

    public async Task<IReadOnlyList<LeaveRequestHistory>> GetHistoryAsync(int leaveRequestId, CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveRequestHistory>()
            .AsNoTracking()
            .Where(history => history.LeaveRequestId == leaveRequestId)
            .OrderBy(history => history.ChangedDate)
            .ThenBy(history => history.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<(int LeaveRequestId, DateOnly Date)>> FindOverlapsAsync(
        int employeeId,
        DateOnly firstDate,
        DateOnly lastDate,
        int? excludingRequestId,
        CancellationToken cancellationToken)
    {
        var rows = await dbContext.Set<LeaveRequestDay>()
            .AsNoTracking()
            .Where(day => day.EmployeeId == employeeId && day.IsActive && day.LeaveDate >= firstDate && day.LeaveDate <= lastDate
                && day.LeaveRequestId != excludingRequestId)
            .Select(day => new { day.LeaveRequestId, day.LeaveDate })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => (row.LeaveRequestId, row.LeaveDate))];
    }

    public async Task<IReadOnlyList<CalendarLeaveDay>> GetLeaveDaysAsync(
        IReadOnlyCollection<int> employeeIds,
        DateOnly firstDate,
        DateOnly lastDate,
        IReadOnlyCollection<LeaveRequestStatus>? statuses,
        CancellationToken cancellationToken)
    {
        var requests = dbContext.Set<LeaveRequest>().AsNoTracking();
        if (statuses is { Count: > 0 })
        {
            requests = requests.Where(request => statuses.Contains(request.Status));
        }

        var rows = await (
                from day in dbContext.Set<LeaveRequestDay>().AsNoTracking()
                join request in requests on day.LeaveRequestId equals request.Id
                join type in dbContext.Set<LeaveType>() on request.LeaveTypeId equals type.Id
                join classification in dbContext.Set<LeaveClassificationRow>() on type.LeaveClassificationId equals classification.Id into classifications
                from classification in classifications.DefaultIfEmpty()
                where employeeIds.Contains(day.EmployeeId) && day.IsActive && day.LeaveDate >= firstDate && day.LeaveDate <= lastDate
                orderby day.LeaveDate, request.Id
                select new
                {
                    day.EmployeeId,
                    day.LeaveDate,
                    request.Id,
                    request.Status,
                    request.LeaveTypeId,
                    LeaveType = type.Description,
                    Color = classification == null ? null : classification.Color,
                    request.BalanceUnit,
                    day.Portion,
                    day.ChargedUnits,
                    day.Exclusion,
                })
            .ToListAsync(cancellationToken);

        return [.. rows.Select(row => new CalendarLeaveDay(
            row.EmployeeId,
            row.LeaveDate,
            row.Id,
            row.Status,
            row.LeaveTypeId,
            row.LeaveType,
            string.IsNullOrWhiteSpace(row.Color) ? null : row.Color.Trim(),
            row.BalanceUnit,
            row.Portion,
            row.ChargedUnits,
            row.Exclusion))];
    }

    /// <summary>Requests that count as occurrences of the document rule: every live request, drafts included (agreed 2026-10-29).</summary>
    private static readonly LeaveRequestStatus[] LodgedStatuses =
        [LeaveRequestStatus.Draft, LeaveRequestStatus.Submitted, LeaveRequestStatus.Approved, LeaveRequestStatus.CancellationRequested];

    public Task<int> CountOccurrencesAsync(
        int employeeId,
        int leaveTypeId,
        DateOnly firstDate,
        DateOnly lastDate,
        int? excludingRequestId,
        CancellationToken cancellationToken) =>
        dbContext.Set<LeaveRequest>()
            .AsNoTracking()
            .CountAsync(request => request.EmployeeId == employeeId && request.LeaveTypeId == leaveTypeId
                && LodgedStatuses.Contains(request.Status)
                && request.StartDate >= firstDate && request.StartDate <= lastDate
                && request.Id != excludingRequestId,
                cancellationToken);

    public async Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(work);

        // Join a transaction the caller already started (a bulk import, or a test that rolls everything back). A failed
        // unit of work is undone to a savepoint, as it would be rolled back on its own, and the caller carries on.
        if (dbContext.Database.CurrentTransaction is { } outer)
        {
            var savepoint = "pl_" + Guid.NewGuid().ToString("N")[..12];
            await outer.CreateSavepointAsync(savepoint, cancellationToken);
            var joined = await work();
            if (joined.Status != OperationStatus.Succeeded)
            {
                await outer.RollbackToSavepointAsync(savepoint, cancellationToken);
            }

            return joined;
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

    public async Task InsertAsync(LeaveRequest request, CancellationToken cancellationToken)
    {
        dbContext.Set<LeaveRequest>().Add(request);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<bool> TryUpdateAsync(LeaveRequest updated, LeaveRequest expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updated);
        ArgumentNullException.ThrowIfNull(expected);

        var rows = dbContext.Set<LeaveRequest>().Where(request => request.Id == expected.Id);
        if (expected.ModifiedDate is DateTime modified)
        {
            rows = rows.Where(request => request.ModifiedDate == modified);
        }
        else
        {
            var created = expected.CreatedDate;
            rows = rows.Where(request => request.ModifiedDate == null && request.CreatedDate == created);
        }

        var affected = await rows.ExecuteUpdateAsync(set => set
            .SetProperty(request => request.LeaveTypeId, updated.LeaveTypeId)
            .SetProperty(request => request.Status, updated.Status)
            .SetProperty(request => request.UploadBatchId, updated.UploadBatchId)
            .SetProperty(request => request.StartDate, updated.StartDate)
            .SetProperty(request => request.EndDate, updated.EndDate)
            .SetProperty(request => request.FirstDayIsHalfDay, updated.FirstDayIsHalfDay)
            .SetProperty(request => request.LastDayIsHalfDay, updated.LastDayIsHalfDay)
            .SetProperty(request => request.LeaveReasonId, updated.LeaveReasonId)
            .SetProperty(request => request.LeaveReasonDescription, updated.LeaveReasonDescription)
            .SetProperty(request => request.ManualDocumentNumber, updated.ManualDocumentNumber)
            .SetProperty(request => request.Notes, updated.Notes)
            .SetProperty(request => request.LeaveBaseType, updated.LeaveBaseType)
            .SetProperty(request => request.IncludePublicHolidays, updated.IncludePublicHolidays)
            .SetProperty(request => request.BalanceUnit, updated.BalanceUnit)
            .SetProperty(request => request.TotalUnits, updated.TotalUnits)
            .SetProperty(request => request.ScheduleFingerprint, updated.ScheduleFingerprint)
            .SetProperty(request => request.CalculatedDate, updated.CalculatedDate)
            .SetProperty(request => request.SubmittedBy, updated.SubmittedBy)
            .SetProperty(request => request.SubmittedDate, updated.SubmittedDate)
            .SetProperty(request => request.DecisionBy, updated.DecisionBy)
            .SetProperty(request => request.DecisionDate, updated.DecisionDate)
            .SetProperty(request => request.DecisionReason, updated.DecisionReason)
            .SetProperty(request => request.CancelledBy, updated.CancelledBy)
            .SetProperty(request => request.CancelledDate, updated.CancelledDate)
            .SetProperty(request => request.CancellationReason, updated.CancellationReason)
            .SetProperty(request => request.ModifiedBy, updated.ModifiedBy)
            .SetProperty(request => request.ModifiedDate, updated.ModifiedDate),
            cancellationToken);
        if (affected != 1)
        {
            return false;
        }

        // The header matched the version read, so this save owns the request.
        var days = dbContext.Set<LeaveRequestDay>().Where(day => day.LeaveRequestId == expected.Id);
        if (SameDaysApartFromActive(expected.Days, updated.Days))
        {
            // A status change (Submit, Approve, Decline, Cancel): keep the stored days, and with them their day
            // allocations (ON DELETE CASCADE), and only set the active flag. Re-activation can hit the overlap index.
            foreach (var group in updated.Days.GroupBy(day => day.IsActive))
            {
                var dates = group.Select(day => day.LeaveDate).ToList();
                var active = group.Key;
                await DbExceptionTranslator.RunAsync(
                    () => days.Where(day => dates.Contains(day.LeaveDate) && day.IsActive != active)
                        .ExecuteUpdateAsync(set => set.SetProperty(day => day.IsActive, active), cancellationToken));
            }

            Detach(expected.Id);
            return true;
        }

        // An edit: the days are replaced as a whole (their allocations go too; the caller writes new ones). Days saved
        // earlier through this context are still tracked; forget them so the replacements can be added.
        await days.ExecuteDeleteAsync(cancellationToken);
        Detach(expected.Id);
        dbContext.Set<LeaveRequestDay>().AddRange(updated.Days);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
        Detach(expected.Id);
        return true;
    }

    public async Task ReplaceAllocationsAsync(int leaveRequestId, IReadOnlyList<DayAllocation> allocations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(allocations);
        var rows = dbContext.Set<LeaveRequestDayAllocationRow>();
        await rows.Where(row => row.LeaveRequestId == leaveRequestId).ExecuteDeleteAsync(cancellationToken);
        foreach (var entry in dbContext.ChangeTracker.Entries<LeaveRequestDayAllocationRow>().Where(e => e.Entity.LeaveRequestId == leaveRequestId).ToList())
        {
            entry.State = EntityState.Detached;
        }

        // One row per date, rule and sign: the allocator gives each date at most one positive and one negative share
        // per rule, but merge defensively so the primary key always holds.
        rows.AddRange(allocations
            .GroupBy(a => (a.Date, a.LeaveTypeRuleId, a.IsNegative))
            .Select(g => new LeaveRequestDayAllocationRow
            {
                LeaveRequestId = leaveRequestId,
                LeaveDate = g.Key.Date,
                LeaveTypeRuleId = g.Key.LeaveTypeRuleId,
                IsNegative = g.Key.IsNegative,
                Units = g.Sum(a => a.Units),
            }));
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
        foreach (var entry in dbContext.ChangeTracker.Entries<LeaveRequestDayAllocationRow>().Where(e => e.Entity.LeaveRequestId == leaveRequestId).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    public async Task<IReadOnlyList<DayAllocation>> GetAllocationsAsync(int leaveRequestId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Set<LeaveRequestDayAllocationRow>()
            .AsNoTracking()
            .Where(row => row.LeaveRequestId == leaveRequestId)
            .OrderBy(row => row.LeaveDate)
            .ThenBy(row => row.LeaveTypeRuleId)
            .ThenBy(row => row.IsNegative)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => new DayAllocation(row.LeaveDate, row.LeaveTypeRuleId, row.Units, row.IsNegative))];
    }

    /// <summary>The same dates with the same calculated values; only the active flag may differ.</summary>
    internal static bool SameDaysApartFromActive(IReadOnlyCollection<LeaveRequestDay> stored, IReadOnlyCollection<LeaveRequestDay> updated)
    {
        if (stored.Count != updated.Count)
        {
            return false;
        }

        var byDate = stored.ToDictionary(day => day.LeaveDate);
        return updated.All(day => byDate.TryGetValue(day.LeaveDate, out var old)
            && old.ShiftRotationId == day.ShiftRotationId
            && old.RotationWeekId == day.RotationWeekId
            && old.WeekNo == day.WeekNo
            && old.ShiftId == day.ShiftId
            && old.ShiftName == day.ShiftName
            && old.ScheduledHours == day.ScheduledHours
            && old.PublicHolidayId == day.PublicHolidayId
            && old.PublicHolidayName == day.PublicHolidayName
            && old.Portion == day.Portion
            && old.ChargedUnits == day.ChargedUnits
            && old.Exclusion == day.Exclusion);
    }

    private void Detach(int leaveRequestId)
    {
        foreach (var entry in dbContext.ChangeTracker.Entries<LeaveRequestDay>().Where(e => e.Entity.LeaveRequestId == leaveRequestId).ToList())
        {
            entry.State = EntityState.Detached;
        }

        foreach (var entry in dbContext.ChangeTracker.Entries<LeaveRequest>().Where(e => e.Entity.Id == leaveRequestId).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    public async Task AddHistoryAsync(LeaveRequestHistory history, CancellationToken cancellationToken)
    {
        dbContext.Set<LeaveRequestHistory>().Add(history);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }
}

/// <summary>Balances per Leave Type rule from dbo.Leave_Ledger, less units held by submitted (undecided) requests, negative adjustments and encashments.</summary>
internal sealed class LeaveBalanceReader(PlatinumLeaveDbContext dbContext) : ILeaveBalanceReader
{
    public async Task<IReadOnlyList<RuleBalance>> GetAsync(int employeeId, int leaveTypeId, DateOnly asOf, int? excludingRequestId, int? excludingAdjustmentId, CancellationToken cancellationToken)
    {
        var rules = await dbContext.Set<LeaveTypeRule>()
            .AsNoTracking()
            .Where(rule => rule.LeaveTypeId == leaveTypeId)
            .OrderBy(rule => rule.DeductionPriority)
            .Select(rule => new { rule.Id, rule.DeductionPriority, rule.Description, rule.StartDate, rule.EndDate })
            .ToListAsync(cancellationToken);

        var ledger = await dbContext.Set<LedgerEntryRow>()
            .AsNoTracking()
            .Where(entry => entry.EmployeeId == employeeId && entry.LeaveTypeId == leaveTypeId)
            .GroupBy(entry => new { entry.LeaveTypeRuleId, entry.EntryType })
            .Select(group => new { group.Key.LeaveTypeRuleId, group.Key.EntryType, Units = group.Sum(entry => entry.Units) })
            .ToListAsync(cancellationToken);

        // Entries dated after asOf that count only from their date: credits (positive entries that are not reversals),
        // and cycle-end forfeits and their reversals (so leave dated in an old cycle can still use what the cycle end
        // forfeits, and carried units serve leave until their expiry), and the same for termination entries (leave
        // captured late for the last days employed still sees the balance). Any other reversal cancels a debit (or
        // credit) and counts whatever its date, like the entry it reverses.
        const byte cycleEnd = (byte)LedgerSourceKind.CycleEnd;
        const byte termination = (byte)LedgerSourceKind.Termination;
        var laterCredits = (await dbContext.Set<LedgerEntryRow>()
                .AsNoTracking()
                .Where(entry => entry.EmployeeId == employeeId && entry.LeaveTypeId == leaveTypeId && entry.EffectiveDate > asOf
                    && ((entry.Units > 0m && entry.ReversesEntryId == null) || entry.SourceKind == cycleEnd || entry.SourceKind == termination))
                .GroupBy(entry => new { entry.LeaveTypeRuleId, entry.EffectiveDate })
                .Select(group => new { group.Key.LeaveTypeRuleId, group.Key.EffectiveDate, Units = group.Sum(entry => entry.Units) })
                .ToListAsync(cancellationToken))
            .ToLookup(row => row.LeaveTypeRuleId, row => new DatedCredit(row.EffectiveDate, row.Units));

        var pending = await (
                from allocation in dbContext.Set<LeaveRequestDayAllocationRow>()
                join request in dbContext.Set<LeaveRequest>() on allocation.LeaveRequestId equals request.Id
                where request.EmployeeId == employeeId && request.LeaveTypeId == leaveTypeId
                    && request.Status == LeaveRequestStatus.Submitted && request.Id != excludingRequestId
                group allocation by allocation.LeaveTypeRuleId into rule
                select new { LeaveTypeRuleId = rule.Key, Units = rule.Sum(a => a.Units) })
            .ToDictionaryAsync(row => row.LeaveTypeRuleId, row => row.Units, cancellationToken);

        // Submitted negative adjustments and encashments hold their units too (stored negative); positive adjustments
        // and opening balances add nothing until they are approved and posted.
        var pendingAdjustments = await dbContext.Set<LeaveAdjustment>()
            .AsNoTracking()
            .Where(adjustment => adjustment.EmployeeId == employeeId && adjustment.LeaveTypeId == leaveTypeId
                && adjustment.Status == LeaveRequestStatus.Submitted && adjustment.Units < 0m && adjustment.Id != excludingAdjustmentId)
            .GroupBy(adjustment => adjustment.LeaveTypeRuleId)
            .Select(rule => new { LeaveTypeRuleId = rule.Key, Units = -rule.Sum(a => a.Units) })
            .ToListAsync(cancellationToken);
        foreach (var held in pendingAdjustments)
        {
            pending[held.LeaveTypeRuleId] = pending.GetValueOrDefault(held.LeaveTypeRuleId) + held.Units;
        }

        decimal Sum(int ruleId, byte entryType) =>
            ledger.Where(row => row.LeaveTypeRuleId == ruleId && row.EntryType == entryType).Sum(row => row.Units);

        return [.. rules.Select(rule => new RuleBalance(
            rule.Id,
            rule.DeductionPriority,
            rule.Description,
            rule.StartDate,
            rule.EndDate,
            Opening: Sum(rule.Id, LedgerEntryTypes.Opening),
            Accrued: Sum(rule.Id, LedgerEntryTypes.Accrual),
            CarriedForward: Sum(rule.Id, LedgerEntryTypes.CarryForward),
            Adjusted: Sum(rule.Id, LedgerEntryTypes.Adjustment),
            Taken: Sum(rule.Id, LedgerEntryTypes.Taken),
            Forfeited: Sum(rule.Id, LedgerEntryTypes.Forfeit),
            Encashed: Sum(rule.Id, LedgerEntryTypes.Encashed),
            Pending: pending.GetValueOrDefault(rule.Id),
            AsOf: asOf,
            LaterCredits: [.. laterCredits[rule.Id].OrderBy(credit => credit.Date)]))];
    }
}

/// <summary>
/// Whether an employee has used V2 leave: any ledger entry, or any request past draft that was not declined or
/// cancelled. Once they have, direct assignment changes are refused; a scheme change (Change Scheme) governs them. An
/// open or approved scheme change refuses them too: the change owns the employee's assignments from then on.
/// </summary>
internal sealed class LeaveEmployeeUsage(PlatinumLeaveDbContext dbContext) : IEmployeeLeaveUsage
{
    private const string Refusal =
        "The employee already has V2 leave (submitted or approved requests, or balance entries), so assignments cannot be changed directly. " +
        "Use Change Scheme to move them to another scheme or to Not Entitled.";

    private const string SchemeChangeRefusal =
        "The employee has a scheme change (open or approved), so assignments cannot be changed directly. " +
        "Use Change Scheme to move them to another scheme or to Not Entitled.";

    private static readonly LeaveRequestStatus[] SchemeChangeStatuses =
        [LeaveRequestStatus.Draft, LeaveRequestStatus.Submitted, LeaveRequestStatus.Approved];

    private static readonly LeaveRequestStatus[] UsedStatuses =
        [LeaveRequestStatus.Submitted, LeaveRequestStatus.Approved, LeaveRequestStatus.CancellationRequested];

    public async Task<DirectChangeCheck> CheckAsync(int employeeId, CancellationToken cancellationToken) =>
        await CheckAllAsync([employeeId], cancellationToken);

    public async Task<DirectChangeCheck> CheckAllAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(employeeIds);
        if (employeeIds.Count == 0)
        {
            return DirectChangeCheck.Allow;
        }

        var ids = employeeIds.Distinct().ToList();
        if (await dbContext.Set<Domain.SchemeChanges.SchemeChange>().AnyAsync(change => ids.Contains(change.EmployeeId) && SchemeChangeStatuses.Contains(change.Status), cancellationToken))
        {
            return new DirectChangeCheck(false, SchemeChangeRefusal);
        }

        var used = await dbContext.Set<LedgerEntryRow>().AnyAsync(entry => ids.Contains(entry.EmployeeId), cancellationToken)
            || await dbContext.Set<LeaveRequest>().AnyAsync(request => ids.Contains(request.EmployeeId) && UsedStatuses.Contains(request.Status), cancellationToken);
        return used ? new DirectChangeCheck(false, Refusal) : DirectChangeCheck.Allow;
    }
}

/// <summary>
/// Whether a Leave Type or one of its rules has V2 balances or transactions (locks the Balance Unit, blocks rule
/// deletion). Every request and adjustment counts, cancelled ones too: their rows still reference the type and rule.
/// </summary>
internal sealed class LeaveTypeUsage(PlatinumLeaveDbContext dbContext) : ILeaveTypeUsage
{
    public async Task<bool> LeaveTypeHasBalancesOrTransactionsAsync(int leaveTypeId, CancellationToken cancellationToken) =>
        await dbContext.Set<LedgerEntryRow>().AnyAsync(entry => entry.LeaveTypeId == leaveTypeId, cancellationToken)
        || await dbContext.Set<LeaveRequest>().AnyAsync(request => request.LeaveTypeId == leaveTypeId, cancellationToken)
        || await dbContext.Set<LeaveAdjustment>().AnyAsync(adjustment => adjustment.LeaveTypeId == leaveTypeId, cancellationToken);

    public async Task<bool> RuleHasBalancesOrTransactionsAsync(int ruleId, CancellationToken cancellationToken) =>
        await dbContext.Set<LedgerEntryRow>().AnyAsync(entry => entry.LeaveTypeRuleId == ruleId, cancellationToken)
        || await dbContext.Set<LeaveRequestDayAllocationRow>().AnyAsync(allocation => allocation.LeaveTypeRuleId == ruleId, cancellationToken)
        || await dbContext.Set<LeaveAdjustment>().AnyAsync(adjustment => adjustment.LeaveTypeRuleId == ruleId, cancellationToken);
}

/// <summary>
/// V3 §31: a scheme's Leave Type link is in use when an employee assigned to the scheme has balances or live
/// transactions (not declined or cancelled) of that Leave Type within the link's period.
/// </summary>
internal sealed class LeaveSchemeUsage(PlatinumLeaveDbContext dbContext) : ILeaveSchemeUsage
{
    private static readonly LeaveRequestStatus[] Dead = [LeaveRequestStatus.Declined, LeaveRequestStatus.Cancelled];

    public bool IsAvailable => true;

    public async Task<bool> LinkIsReferencedAsync(int linkId, CancellationToken cancellationToken)
    {
        var link = await dbContext.Set<LeaveSchemeLeaveType>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == linkId, cancellationToken);
        if (link is null)
        {
            return false;
        }

        var employees = dbContext.Set<EmployeeLeaveAssignment>().AsNoTracking()
            .Where(a => a.LeaveSchemeId == link.LeaveSchemeId && a.Status == AssignmentStatus.Active
                && a.StartDate <= link.EndDate && link.StartDate <= a.EndDate)
            .Select(a => a.EmployeeId);

        return await dbContext.Set<LedgerEntryRow>().AnyAsync(
                   e => employees.Contains(e.EmployeeId) && e.LeaveTypeId == link.LeaveTypeId
                       && e.EffectiveDate >= link.StartDate && e.EffectiveDate <= link.EndDate, cancellationToken)
               || await dbContext.Set<LeaveRequest>().AnyAsync(
                   r => employees.Contains(r.EmployeeId) && r.LeaveTypeId == link.LeaveTypeId && !Dead.Contains(r.Status)
                       && r.StartDate <= link.EndDate && link.StartDate <= r.EndDate, cancellationToken)
               || await dbContext.Set<LeaveAdjustment>().AnyAsync(
                   j => employees.Contains(j.EmployeeId) && j.LeaveTypeId == link.LeaveTypeId && !Dead.Contains(j.Status)
                       && j.EffectiveDate >= link.StartDate && j.EffectiveDate <= link.EndDate, cancellationToken);
    }
}
