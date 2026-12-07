using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.Accruals;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.SchemeChanges;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.Ledger;
using Platinum.Leave.Domain.SchemeChanges;
using Platinum.Leave.Infrastructure.Persistence.Accruals;
using Platinum.Leave.Infrastructure.Persistence.Configurations;
using Platinum.Leave.Infrastructure.Persistence.Employees;
using Platinum.Leave.Infrastructure.Persistence.LeaveRequests;

namespace Platinum.Leave.Infrastructure.Persistence.SchemeChanges;

// dbo.Leave_SchemeChange, Leave_SchemeChangeType, Leave_SchemeChangeHistory and Leave_SchemeChangeLine
// (docs/database/25-leave-scheme-changes.sql; created manually, no EF migrations).

internal sealed class SchemeChangeConfiguration : IEntityTypeConfiguration<SchemeChange>
{
    public void Configure(EntityTypeBuilder<SchemeChange> builder)
    {
        builder.ToTable("Leave_SchemeChange", "dbo");
        builder.HasKey(change => change.Id);
        builder.Property(change => change.Id).ValueGeneratedOnAdd();

        builder.Ignore(change => change.Decisions);
        builder.Ignore(change => change.Details);
        builder.Ignore(change => change.Version);
        builder.Ignore(change => change.IsDraft);
        builder.Ignore(change => change.IsOpen);
        builder.Ignore(change => change.DocumentNumber);
        builder.Ignore(change => change.LastDayOfOldAssignment);

        builder.Property(change => change.ToAssignmentType).HasConversion<byte>();
        builder.Property(change => change.Status).HasConversion<byte>();
        builder.Property(change => change.Reason).HasMaxLength(SchemeChangeDetails.ReasonMaxLength).IsRequired();
        builder.Property(change => change.DecisionReason).HasMaxLength(500);
        builder.Property(change => change.CancellationReason).HasMaxLength(500);

        builder.Property(change => change.SubmittedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(change => change.DecisionDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(change => change.CancelledDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(change => change.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(change => change.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

/// <summary>dbo.Leave_SchemeChangeType: one decision per ending or new Leave Type.</summary>
internal sealed class SchemeChangeTypeRow
{
    public int Id { get; set; }

    public int SchemeChangeId { get; set; }

    public int LeaveTypeId { get; set; }

    public byte TypeGroup { get; set; }

    public byte? BalanceAction { get; set; }

    public int? TargetLeaveTypeId { get; set; }

    public DateOnly? CycleStartDate { get; set; }

    public SchemeChangeDecision ToDecision() => new(
        LeaveTypeId,
        (SchemeChangeTypeGroup)TypeGroup,
        BalanceAction is byte action ? (SchemeChangeAction)action : null,
        TargetLeaveTypeId,
        CycleStartDate);
}

internal sealed class SchemeChangeTypeRowConfiguration : IEntityTypeConfiguration<SchemeChangeTypeRow>
{
    public void Configure(EntityTypeBuilder<SchemeChangeTypeRow> builder)
    {
        builder.ToTable("Leave_SchemeChangeType", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedOnAdd();
    }
}

internal sealed class SchemeChangeHistoryConfiguration : IEntityTypeConfiguration<SchemeChangeHistory>
{
    public void Configure(EntityTypeBuilder<SchemeChangeHistory> builder)
    {
        builder.ToTable("Leave_SchemeChangeHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();
        builder.Property(history => history.ChangeType).HasConversion<byte>();
        builder.Property(history => history.ToAssignmentType).HasConversion<byte>();
        builder.Property(history => history.Status).HasConversion<byte>();
        builder.Property(history => history.Reason).HasMaxLength(SchemeChangeDetails.ReasonMaxLength).IsRequired();
        builder.Property(history => history.Decisions).HasMaxLength(SchemeChangeHistory.DecisionsMaxLength);
        builder.Property(history => history.ChangeReason).HasMaxLength(500);
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

/// <summary>dbo.Leave_SchemeChangeLine: how one rule of an ending type was closed.</summary>
internal sealed class SchemeChangeLineRow
{
    public int Id { get; set; }

    public int SchemeChangeId { get; set; }

    public int EmployeeId { get; set; }

    public int LeaveTypeId { get; set; }

    public int LeaveTypeRuleId { get; set; }

    public DateOnly EffectiveDate { get; set; }

    public byte Outcome { get; set; }

    public decimal BalanceUnits { get; set; }

    public decimal PostedUnits { get; set; }

    public decimal LaterUnits { get; set; }

    public int? TargetLeaveTypeId { get; set; }

    public int? TargetLeaveTypeRuleId { get; set; }

    public bool IsCurrent { get; set; }

    public DateTime CreatedAt { get; set; }

    public int CreatedBy { get; set; }

    public DateTime? SupersededAt { get; set; }

    public int? SupersededBy { get; set; }
}

internal sealed class SchemeChangeLineRowConfiguration : IEntityTypeConfiguration<SchemeChangeLineRow>
{
    public void Configure(EntityTypeBuilder<SchemeChangeLineRow> builder)
    {
        builder.ToTable("Leave_SchemeChangeLine", "dbo");
        builder.HasKey(row => row.Id);
        foreach (var amount in new[] { nameof(SchemeChangeLineRow.BalanceUnits), nameof(SchemeChangeLineRow.PostedUnits), nameof(SchemeChangeLineRow.LaterUnits) })
        {
            builder.Property(amount).HasPrecision(18, 4);
        }

        builder.Property(row => row.CreatedAt).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(row => row.SupersededAt).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

internal sealed class SchemeChangeRepository(PlatinumLeaveDbContext dbContext, TimeProvider timeProvider) : ISchemeChangeRepository
{
    private static readonly LeaveRequestStatus[] OpenStatuses = [LeaveRequestStatus.Draft, LeaveRequestStatus.Submitted];

    private static readonly LeaveRequestStatus[] LodgedStatuses =
        [LeaveRequestStatus.Submitted, LeaveRequestStatus.Approved, LeaveRequestStatus.CancellationRequested];

    private static readonly byte[] CompletedRuns = [(byte)AccrualRunStatus.Completed, (byte)AccrualRunStatus.CompletedWithErrors];

    public async Task<SchemeChange?> GetAsync(int id, CancellationToken cancellationToken)
    {
        var change = await dbContext.Set<SchemeChange>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        return change is null ? null : await WithDecisionsAsync(change, cancellationToken);
    }

    public async Task<SchemeChange?> GetOpenAsync(int employeeId, CancellationToken cancellationToken)
    {
        var change = await dbContext.Set<SchemeChange>().AsNoTracking()
            .FirstOrDefaultAsync(c => c.EmployeeId == employeeId && OpenStatuses.Contains(c.Status), cancellationToken);
        return change is null ? null : await WithDecisionsAsync(change, cancellationToken);
    }

    public async Task<IReadOnlyList<SchemeChangeSummary>> SearchAsync(int? employeeId, CancellationToken cancellationToken)
    {
        var changes = dbContext.Set<SchemeChange>().AsNoTracking();
        if (employeeId is int only)
        {
            changes = changes.Where(c => c.EmployeeId == only);
        }

        var rows = await (
                from change in changes
                join employee in dbContext.Set<EmployeeRow>() on change.EmployeeId equals employee.Id
                join assignment in dbContext.Set<EmployeeLeaveAssignment>() on change.FromAssignmentId equals assignment.Id
                join toScheme in dbContext.Set<LeaveScheme>() on change.ToLeaveSchemeId equals toScheme.Id into toSchemes
                from toScheme in toSchemes.DefaultIfEmpty()
                join fromScheme in dbContext.Set<LeaveScheme>() on assignment.LeaveSchemeId equals fromScheme.Id into fromSchemes
                from fromScheme in fromSchemes.DefaultIfEmpty()
                orderby change.EffectiveDate descending, change.Id descending
                select new
                {
                    change.Id,
                    change.EmployeeId,
                    employee.EmpCode,
                    employee.FirstName,
                    employee.Surname,
                    change.ToAssignmentType,
                    change.ToLeaveSchemeId,
                    ToScheme = toScheme == null ? null : toScheme.Description,
                    FromLeaveSchemeId = assignment.LeaveSchemeId,
                    FromScheme = fromScheme == null ? null : fromScheme.Description,
                    change.EffectiveDate,
                    change.Status,
                    change.CreatedBy,
                    change.CreatedDate,
                })
            .Take(2000)
            .ToListAsync(cancellationToken);

        return [.. rows.Select(row => new SchemeChangeSummary(
            row.Id,
            row.EmployeeId,
            string.IsNullOrWhiteSpace(row.EmpCode) ? null : row.EmpCode.Trim(),
            $"{row.Surname.Trim()}, {row.FirstName.Trim()}",
            row.ToAssignmentType,
            row.ToLeaveSchemeId,
            row.ToScheme,
            row.FromLeaveSchemeId,
            row.FromScheme,
            row.EffectiveDate,
            row.Status,
            row.CreatedBy,
            row.CreatedDate))];
    }

    public async Task<IReadOnlyList<SchemeChangeHistory>> GetHistoryAsync(int schemeChangeId, CancellationToken cancellationToken) =>
        await dbContext.Set<SchemeChangeHistory>().AsNoTracking()
            .Where(history => history.SchemeChangeId == schemeChangeId)
            .OrderBy(history => history.ChangedDate)
            .ThenBy(history => history.Id)
            .ToListAsync(cancellationToken);

    public async Task InsertAsync(SchemeChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        dbContext.Set<SchemeChange>().Add(change);
        try
        {
            await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
        }
        finally
        {
            dbContext.Entry(change).State = EntityState.Detached;
        }

        await AddDecisionsAsync(change, cancellationToken);
    }

    public async Task<bool> TryUpdateAsync(SchemeChange updated, SchemeChange expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updated);
        ArgumentNullException.ThrowIfNull(expected);

        var rows = dbContext.Set<SchemeChange>().Where(change => change.Id == expected.Id);
        if (expected.ModifiedDate is DateTime modified)
        {
            rows = rows.Where(change => change.ModifiedDate == modified);
        }
        else
        {
            var created = expected.CreatedDate;
            rows = rows.Where(change => change.ModifiedDate == null && change.CreatedDate == created);
        }

        foreach (var entry in dbContext.ChangeTracker.Entries<SchemeChange>().Where(e => e.Entity.Id == expected.Id).ToList())
        {
            entry.State = EntityState.Detached;
        }

        var saved = await rows.ExecuteUpdateAsync(set => set
            .SetProperty(change => change.FromAssignmentId, updated.FromAssignmentId)
            .SetProperty(change => change.ToAssignmentType, updated.ToAssignmentType)
            .SetProperty(change => change.ToLeaveSchemeId, updated.ToLeaveSchemeId)
            .SetProperty(change => change.EffectiveDate, updated.EffectiveDate)
            .SetProperty(change => change.Reason, updated.Reason)
            .SetProperty(change => change.Status, updated.Status)
            .SetProperty(change => change.NewAssignmentId, updated.NewAssignmentId)
            .SetProperty(change => change.SubmittedBy, updated.SubmittedBy)
            .SetProperty(change => change.SubmittedDate, updated.SubmittedDate)
            .SetProperty(change => change.DecisionBy, updated.DecisionBy)
            .SetProperty(change => change.DecisionDate, updated.DecisionDate)
            .SetProperty(change => change.DecisionReason, updated.DecisionReason)
            .SetProperty(change => change.CancelledBy, updated.CancelledBy)
            .SetProperty(change => change.CancelledDate, updated.CancelledDate)
            .SetProperty(change => change.CancellationReason, updated.CancellationReason)
            .SetProperty(change => change.ModifiedBy, updated.ModifiedBy)
            .SetProperty(change => change.ModifiedDate, updated.ModifiedDate),
            cancellationToken) == 1;
        if (!saved)
        {
            return false;
        }

        // The decisions are replaced only when they differ (a status change keeps them).
        var stored = await DecisionsAsync(expected.Id, cancellationToken);
        if (!stored.SequenceEqual(updated.Decisions))
        {
            await dbContext.Set<SchemeChangeTypeRow>().Where(row => row.SchemeChangeId == expected.Id).ExecuteDeleteAsync(cancellationToken);
            await AddDecisionsAsync(updated, cancellationToken);
        }

        return true;
    }

    public async Task AddHistoryAsync(SchemeChangeHistory history, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(history);
        dbContext.Set<SchemeChangeHistory>().Add(history);
        try
        {
            await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
        }
        finally
        {
            dbContext.Entry(history).State = EntityState.Detached;
        }
    }

    public async Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(work);

        // Join a transaction the caller already started (the approval engine, or a test that rolls back).
        if (dbContext.Database.CurrentTransaction is not null)
        {
            return await work();
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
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
        finally
        {
            // Rows added by a rolled-back attempt must not be saved by a later SaveChanges.
            dbContext.ChangeTracker.Clear();
        }
    }

    // ---- facts ------------------------------------------------------------------------------------------------------

    public async Task<DateOnly?> GetLastAccruedPeriodEndAsync(int employeeId, CancellationToken cancellationToken) =>
        await (
                from line in dbContext.Set<AccrualRunLineRow>()
                join run in dbContext.Set<AccrualRunRow>() on line.AccrualRunId equals run.Id
                where line.EmployeeId == employeeId && CompletedRuns.Contains(run.Status)
                select (DateOnly?)run.PeriodEndDate)
            .MaxAsync(cancellationToken);

    public async Task<IReadOnlyList<BlockingTransaction>> GetTransactionsFromAsync(
        int employeeId,
        IReadOnlyCollection<int> leaveTypeIds,
        DateOnly from,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leaveTypeIds);
        var requests = await dbContext.Set<LeaveRequest>().AsNoTracking()
            .Where(r => r.EmployeeId == employeeId && leaveTypeIds.Contains(r.LeaveTypeId) && LodgedStatuses.Contains(r.Status) && r.EndDate >= from)
            .Select(r => new { r.Id, r.LeaveTypeId, r.StartDate, r.EndDate, r.Status })
            .ToListAsync(cancellationToken);
        var adjustments = await dbContext.Set<LeaveAdjustment>().AsNoTracking()
            .Where(a => a.EmployeeId == employeeId && leaveTypeIds.Contains(a.LeaveTypeId) && LodgedStatuses.Contains(a.Status) && a.EffectiveDate >= from)
            .Select(a => new { a.Id, a.LeaveTypeId, a.EffectiveDate, a.Status })
            .ToListAsync(cancellationToken);
        return [.. requests.Select(r => new BlockingTransaction($"LR-{r.Id}", r.LeaveTypeId, r.StartDate, r.EndDate, r.Status))
            .Concat(adjustments.Select(a => new BlockingTransaction($"LA-{a.Id}", a.LeaveTypeId, a.EffectiveDate, a.EffectiveDate, a.Status)))
            .OrderBy(t => t.StartDate)];
    }

    public async Task<IReadOnlyList<SchemeChangeLedgerRow>> GetLedgerAsync(int employeeId, IReadOnlyCollection<int> leaveTypeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leaveTypeIds);
        return [.. (await dbContext.Set<LedgerEntryRow>().AsNoTracking()
                .Where(entry => entry.EmployeeId == employeeId && leaveTypeIds.Contains(entry.LeaveTypeId))
                .Select(entry => new { entry.LeaveTypeId, entry.LeaveTypeRuleId, entry.EffectiveDate, entry.Units, entry.SourceKind, entry.SourceId })
                .ToListAsync(cancellationToken))
            .Select(row => new SchemeChangeLedgerRow(row.LeaveTypeId, (LedgerSourceKind)row.SourceKind, row.SourceId ?? 0,
                new SchemeChangeLedgerEntry(row.LeaveTypeRuleId, row.EffectiveDate, row.Units, (LedgerSourceKind)row.SourceKind)))];
    }

    // ---- closing lines ----------------------------------------------------------------------------------------------

    public Task<IReadOnlyList<SchemeChange>> GetApprovedDueAsync(DateOnly today, CancellationToken cancellationToken) =>
        ApprovedAsync(dbContext.Set<SchemeChange>().Where(c => c.EffectiveDate <= today), cancellationToken);

    public Task<IReadOnlyList<SchemeChange>> GetApprovedAsync(int employeeId, CancellationToken cancellationToken) =>
        ApprovedAsync(dbContext.Set<SchemeChange>().Where(c => c.EmployeeId == employeeId), cancellationToken);

    private async Task<IReadOnlyList<SchemeChange>> ApprovedAsync(IQueryable<SchemeChange> query, CancellationToken cancellationToken)
    {
        var changes = await query.AsNoTracking()
            .Where(c => c.Status == LeaveRequestStatus.Approved)
            .OrderBy(c => c.EffectiveDate)
            .ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);
        var ids = changes.Select(c => c.Id).ToList();
        var decisions = (await dbContext.Set<SchemeChangeTypeRow>().AsNoTracking()
                .Where(row => ids.Contains(row.SchemeChangeId))
                .OrderBy(row => row.Id)
                .ToListAsync(cancellationToken))
            .ToLookup(row => row.SchemeChangeId, row => row.ToDecision());
        foreach (var change in changes)
        {
            change.UseDecisions(decisions[change.Id]);
        }

        return changes;
    }

    public async Task<IReadOnlyList<StoredSchemeChangeLine>> GetCurrentLinesAsync(int schemeChangeId, CancellationToken cancellationToken) =>
        [.. (await dbContext.Set<SchemeChangeLineRow>().AsNoTracking()
                .Where(line => line.SchemeChangeId == schemeChangeId && line.IsCurrent)
                .ToListAsync(cancellationToken))
            .Select(ToStored)];

    public async Task<IReadOnlySet<int>> GetAllLineIdsAsync(int schemeChangeId, CancellationToken cancellationToken) =>
        (await dbContext.Set<SchemeChangeLineRow>().AsNoTracking()
            .Where(line => line.SchemeChangeId == schemeChangeId)
            .Select(line => line.Id)
            .ToListAsync(cancellationToken))
        .ToHashSet();

    public async Task<int> AddLineAsync(int schemeChangeId, int employeeId, SchemeChangeClosing closing, int userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(closing);
        var row = new SchemeChangeLineRow
        {
            SchemeChangeId = schemeChangeId,
            EmployeeId = employeeId,
            LeaveTypeId = closing.LeaveTypeId,
            LeaveTypeRuleId = closing.LeaveTypeRuleId,
            EffectiveDate = closing.EffectiveDate,
            Outcome = (byte)closing.Outcome,
            BalanceUnits = closing.Balance,
            PostedUnits = closing.PostedUnits,
            LaterUnits = closing.LaterUnits,
            TargetLeaveTypeId = closing.TargetLeaveTypeId,
            TargetLeaveTypeRuleId = closing.TargetLeaveTypeRuleId,
            IsCurrent = true,
            CreatedAt = Now(),
            CreatedBy = userId,
        };
        dbContext.Set<SchemeChangeLineRow>().Add(row);
        try
        {
            await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
        }
        finally
        {
            dbContext.Entry(row).State = EntityState.Detached;
        }

        return row.Id;
    }

    public async Task SupersedeLineAsync(int id, int userId, CancellationToken cancellationToken)
    {
        var now = Now();
        await dbContext.Set<SchemeChangeLineRow>()
            .Where(line => line.Id == id && line.IsCurrent)
            .ExecuteUpdateAsync(set => set
                .SetProperty(line => line.IsCurrent, false)
                .SetProperty(line => line.SupersededAt, now)
                .SetProperty(line => line.SupersededBy, userId), cancellationToken);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private async Task<SchemeChange> WithDecisionsAsync(SchemeChange change, CancellationToken cancellationToken)
    {
        change.UseDecisions(await DecisionsAsync(change.Id, cancellationToken));
        return change;
    }

    private async Task<List<SchemeChangeDecision>> DecisionsAsync(int schemeChangeId, CancellationToken cancellationToken) =>
        [.. (await dbContext.Set<SchemeChangeTypeRow>().AsNoTracking()
                .Where(row => row.SchemeChangeId == schemeChangeId)
                .OrderBy(row => row.Id)
                .ToListAsync(cancellationToken))
            .Select(row => row.ToDecision())];

    private async Task AddDecisionsAsync(SchemeChange change, CancellationToken cancellationToken)
    {
        if (change.Decisions.Count == 0)
        {
            return;
        }

        var rows = change.Decisions.Select(d => new SchemeChangeTypeRow
        {
            SchemeChangeId = change.Id,
            LeaveTypeId = d.LeaveTypeId,
            TypeGroup = (byte)d.TypeGroup,
            BalanceAction = d.Action is SchemeChangeAction action ? (byte)action : null,
            TargetLeaveTypeId = d.TargetLeaveTypeId,
            CycleStartDate = d.CycleStartDate,
        }).ToList();
        dbContext.Set<SchemeChangeTypeRow>().AddRange(rows);
        try
        {
            await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
        }
        finally
        {
            foreach (var row in rows)
            {
                dbContext.Entry(row).State = EntityState.Detached;
            }
        }
    }

    private static StoredSchemeChangeLine ToStored(SchemeChangeLineRow row) => new(
        row.Id,
        row.SchemeChangeId,
        row.EmployeeId,
        new SchemeChangeClosing(row.LeaveTypeId, row.LeaveTypeRuleId, row.EffectiveDate, (SchemeChangeOutcome)row.Outcome, row.BalanceUnits,
            row.LaterUnits, row.TargetLeaveTypeId, row.TargetLeaveTypeRuleId),
        row.CreatedAt,
        row.CreatedBy);

    private DateTime Now()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
