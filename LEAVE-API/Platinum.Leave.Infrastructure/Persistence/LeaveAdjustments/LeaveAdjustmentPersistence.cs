using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveAdjustments;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.Ledger;
using Platinum.Leave.Infrastructure.Persistence.Configurations;
using Platinum.Leave.Infrastructure.Persistence.Employees;
using Platinum.Leave.Infrastructure.Persistence.LeaveRequests;
using Platinum.Leave.Infrastructure.Persistence.Lookups;

namespace Platinum.Leave.Infrastructure.Persistence.LeaveAdjustments;

// Map the tables of docs/database/09-leave-adjustments.sql (created manually; no EF migrations).

internal sealed class LeaveAdjustmentConfiguration : IEntityTypeConfiguration<LeaveAdjustment>
{
    public void Configure(EntityTypeBuilder<LeaveAdjustment> builder)
    {
        builder.ToTable("Leave_Adjustment", "dbo");
        builder.HasKey(adjustment => adjustment.Id);
        builder.Property(adjustment => adjustment.Id).ValueGeneratedOnAdd();

        builder.Ignore(adjustment => adjustment.Version);
        builder.Ignore(adjustment => adjustment.IsDraft);
        builder.Ignore(adjustment => adjustment.DocumentNumber);
        builder.Ignore(adjustment => adjustment.Details);

        builder.Property(adjustment => adjustment.AdjustmentType).HasConversion<byte>();
        builder.Property(adjustment => adjustment.BalanceUnit).HasConversion<byte>();
        builder.Property(adjustment => adjustment.Source).HasConversion<byte>();
        builder.Property(adjustment => adjustment.Status).HasConversion<byte>();
        builder.Property(adjustment => adjustment.Units).HasPrecision(18, 4);
        builder.Property(adjustment => adjustment.Reason).HasMaxLength(LeaveAdjustmentDetails.ReasonMaxLength).IsRequired();
        builder.Property(adjustment => adjustment.ManualDocumentNumber).HasMaxLength(LeaveAdjustmentDetails.ManualDocumentNumberMaxLength);
        builder.Property(adjustment => adjustment.DecisionReason).HasMaxLength(500);
        builder.Property(adjustment => adjustment.CancellationReason).HasMaxLength(500);

        builder.Property(adjustment => adjustment.SubmittedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(adjustment => adjustment.DecisionDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(adjustment => adjustment.CancelledDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(adjustment => adjustment.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(adjustment => adjustment.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

internal sealed class LeaveAdjustmentHistoryConfiguration : IEntityTypeConfiguration<LeaveAdjustmentHistory>
{
    public void Configure(EntityTypeBuilder<LeaveAdjustmentHistory> builder)
    {
        builder.ToTable("Leave_AdjustmentHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();
        builder.Property(history => history.ChangeType).HasConversion<byte>();
        builder.Property(history => history.Status).HasConversion<byte>();
        builder.Property(history => history.AdjustmentType).HasConversion<byte>();
        builder.Property(history => history.Units).HasPrecision(18, 4);
        builder.Property(history => history.Reason).HasMaxLength(LeaveAdjustmentDetails.ReasonMaxLength).IsRequired();
        builder.Property(history => history.ManualDocumentNumber).HasMaxLength(LeaveAdjustmentDetails.ManualDocumentNumberMaxLength);
        builder.Property(history => history.Comment).HasMaxLength(500);
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

internal sealed class LeaveAdjustmentRepository(PlatinumLeaveDbContext dbContext) : ILeaveAdjustmentRepository
{
    private static readonly LeaveRequestStatus[] LiveStatuses =
        [LeaveRequestStatus.Draft, LeaveRequestStatus.Submitted, LeaveRequestStatus.Approved, LeaveRequestStatus.CancellationRequested];

    public Task<LeaveAdjustment?> GetAsync(int id, CancellationToken cancellationToken) =>
        dbContext.Set<LeaveAdjustment>().AsNoTracking().FirstOrDefaultAsync(adjustment => adjustment.Id == id, cancellationToken);

    public Task<IReadOnlyList<LeaveAdjustmentSummary>> SearchAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken) =>
        SearchAsync(dbContext.Set<LeaveAdjustment>().AsNoTracking().Where(adjustment => employeeIds.Contains(adjustment.EmployeeId)), cancellationToken);

    public Task<IReadOnlyList<LeaveAdjustmentSummary>> SearchAsync(int? employeeId, CancellationToken cancellationToken)
    {
        var adjustments = dbContext.Set<LeaveAdjustment>().AsNoTracking();
        if (employeeId is int only)
        {
            adjustments = adjustments.Where(adjustment => adjustment.EmployeeId == only);
        }

        return SearchAsync(adjustments, cancellationToken);
    }

    private async Task<IReadOnlyList<LeaveAdjustmentSummary>> SearchAsync(IQueryable<LeaveAdjustment> adjustments, CancellationToken cancellationToken)
    {
        var rows = await (
                from adjustment in adjustments
                join employee in dbContext.Set<EmployeeRow>() on adjustment.EmployeeId equals employee.Id
                join type in dbContext.Set<LeaveType>() on adjustment.LeaveTypeId equals type.Id
                join rule in dbContext.Set<LeaveTypeRule>() on adjustment.LeaveTypeRuleId equals rule.Id
                join classification in dbContext.Set<LeaveClassificationRow>() on type.LeaveClassificationId equals classification.Id into classifications
                from classification in classifications.DefaultIfEmpty()
                orderby adjustment.EffectiveDate descending, adjustment.Id descending
                select new
                {
                    adjustment.Id,
                    adjustment.EmployeeId,
                    employee.EmpCode,
                    employee.FirstName,
                    employee.Surname,
                    adjustment.LeaveTypeId,
                    LeaveType = type.Description,
                    Color = classification == null ? null : classification.Color,
                    Rule = rule.Description,
                    rule.DeductionPriority,
                    adjustment.AdjustmentType,
                    adjustment.Units,
                    adjustment.BalanceUnit,
                    adjustment.EffectiveDate,
                    adjustment.Status,
                    adjustment.ManualDocumentNumber,
                    adjustment.CreatedDate,
                    adjustment.UploadBatchId,
                })
            .Take(2000)
            .ToListAsync(cancellationToken);

        return [.. rows.Select(row => new LeaveAdjustmentSummary(
            row.Id,
            row.EmployeeId,
            string.IsNullOrWhiteSpace(row.EmpCode) ? null : row.EmpCode.Trim(),
            $"{row.Surname.Trim()}, {row.FirstName.Trim()}",
            row.LeaveTypeId,
            row.LeaveType,
            string.IsNullOrWhiteSpace(row.Color) ? null : row.Color.Trim(),
            $"{row.DeductionPriority}. {row.Rule}",
            row.AdjustmentType,
            row.Units,
            row.BalanceUnit,
            row.EffectiveDate,
            row.Status,
            row.ManualDocumentNumber,
            row.CreatedDate,
            row.UploadBatchId))];
    }

    public async Task<IReadOnlyList<LeaveAdjustmentHistory>> GetHistoryAsync(int leaveAdjustmentId, CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveAdjustmentHistory>()
            .AsNoTracking()
            .Where(history => history.LeaveAdjustmentId == leaveAdjustmentId)
            .OrderBy(history => history.ChangedDate)
            .ThenBy(history => history.Id)
            .ToListAsync(cancellationToken);

    public Task<LeaveAdjustment?> FindLiveOpeningBalanceAsync(int employeeId, int leaveTypeRuleId, int? excludingId, CancellationToken cancellationToken) =>
        dbContext.Set<LeaveAdjustment>()
            .AsNoTracking()
            .FirstOrDefaultAsync(adjustment => adjustment.EmployeeId == employeeId && adjustment.LeaveTypeRuleId == leaveTypeRuleId
                && adjustment.AdjustmentType == LeaveAdjustmentType.OpeningBalance && LiveStatuses.Contains(adjustment.Status)
                && adjustment.Id != excludingId,
                cancellationToken);

    public async Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(work);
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

    public async Task InsertAsync(LeaveAdjustment adjustment, CancellationToken cancellationToken)
    {
        dbContext.Set<LeaveAdjustment>().Add(adjustment);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<bool> TryUpdateAsync(LeaveAdjustment updated, LeaveAdjustment expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updated);
        ArgumentNullException.ThrowIfNull(expected);

        var rows = dbContext.Set<LeaveAdjustment>().Where(adjustment => adjustment.Id == expected.Id);
        if (expected.ModifiedDate is DateTime modified)
        {
            rows = rows.Where(adjustment => adjustment.ModifiedDate == modified);
        }
        else
        {
            var created = expected.CreatedDate;
            rows = rows.Where(adjustment => adjustment.ModifiedDate == null && adjustment.CreatedDate == created);
        }

        foreach (var entry in dbContext.ChangeTracker.Entries<LeaveAdjustment>().Where(e => e.Entity.Id == expected.Id).ToList())
        {
            entry.State = EntityState.Detached;
        }

        return await rows.ExecuteUpdateAsync(set => set
            .SetProperty(adjustment => adjustment.AdjustmentType, updated.AdjustmentType)
            .SetProperty(adjustment => adjustment.LeaveTypeId, updated.LeaveTypeId)
            .SetProperty(adjustment => adjustment.LeaveTypeRuleId, updated.LeaveTypeRuleId)
            .SetProperty(adjustment => adjustment.Units, updated.Units)
            .SetProperty(adjustment => adjustment.BalanceUnit, updated.BalanceUnit)
            .SetProperty(adjustment => adjustment.EffectiveDate, updated.EffectiveDate)
            .SetProperty(adjustment => adjustment.Reason, updated.Reason)
            .SetProperty(adjustment => adjustment.ManualDocumentNumber, updated.ManualDocumentNumber)
            .SetProperty(adjustment => adjustment.Status, updated.Status)
            .SetProperty(adjustment => adjustment.UploadBatchId, updated.UploadBatchId)
            .SetProperty(adjustment => adjustment.SubmittedBy, updated.SubmittedBy)
            .SetProperty(adjustment => adjustment.SubmittedDate, updated.SubmittedDate)
            .SetProperty(adjustment => adjustment.DecisionBy, updated.DecisionBy)
            .SetProperty(adjustment => adjustment.DecisionDate, updated.DecisionDate)
            .SetProperty(adjustment => adjustment.DecisionReason, updated.DecisionReason)
            .SetProperty(adjustment => adjustment.CancelledBy, updated.CancelledBy)
            .SetProperty(adjustment => adjustment.CancelledDate, updated.CancelledDate)
            .SetProperty(adjustment => adjustment.CancellationReason, updated.CancellationReason)
            .SetProperty(adjustment => adjustment.ModifiedBy, updated.ModifiedBy)
            .SetProperty(adjustment => adjustment.ModifiedDate, updated.ModifiedDate),
            cancellationToken) == 1;
    }

    public async Task AddHistoryAsync(LeaveAdjustmentHistory history, CancellationToken cancellationToken)
    {
        dbContext.Set<LeaveAdjustmentHistory>().Add(history);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }
}

/// <summary>Inserts into dbo.Leave_Ledger (append-only; the trigger refuses updates and deletes).</summary>
internal sealed class LeaveLedgerWriter(PlatinumLeaveDbContext dbContext, TimeProvider timeProvider) : ILeaveLedgerWriter
{
    private const byte CurrentCycle = 1;

    public async Task PostAsync(IReadOnlyList<LedgerPosting> postings, int userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(postings);
        var now = Now();
        dbContext.Set<LedgerEntryRow>().AddRange(postings.Select(posting => new LedgerEntryRow
        {
            EmployeeId = posting.EmployeeId,
            LeaveTypeId = posting.LeaveTypeId,
            LeaveTypeRuleId = posting.LeaveTypeRuleId,
            EntryType = (byte)posting.EntryType,
            EffectiveDate = posting.EffectiveDate,
            Units = posting.Units,
            BucketKind = CurrentCycle,
            CycleStartDate = posting.CycleStartDate,
            SourceKind = (byte)posting.SourceKind,
            SourceId = posting.SourceId,
            SourceDate = posting.SourceDate,
            PostedBy = userId,
            PostedAt = now,
        }));
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<int> ReverseSourceAsync(LedgerSourceKind sourceKind, int sourceId, int userId, CancellationToken cancellationToken)
    {
        var kind = (byte)sourceKind;
        var ledger = dbContext.Set<LedgerEntryRow>();
        var open = await ledger
            .AsNoTracking()
            .Where(entry => entry.SourceKind == kind && entry.SourceId == sourceId && entry.ReversesEntryId == null
                && !ledger.Any(reversal => reversal.ReversesEntryId == entry.Id))
            .ToListAsync(cancellationToken);
        var now = Now();
        ledger.AddRange(open.Select(entry => new LedgerEntryRow
        {
            EmployeeId = entry.EmployeeId,
            LeaveTypeId = entry.LeaveTypeId,
            LeaveTypeRuleId = entry.LeaveTypeRuleId,
            EntryType = entry.EntryType,
            EffectiveDate = entry.EffectiveDate,
            Units = -entry.Units,
            BucketKind = entry.BucketKind,
            CycleStartDate = entry.CycleStartDate,
            ExpiryDate = entry.ExpiryDate,
            SourceKind = entry.SourceKind,
            SourceId = entry.SourceId,
            SourceDate = entry.SourceDate,
            ReversesEntryId = entry.Id,
            PostedBy = userId,
            PostedAt = now,
        }));
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
        return open.Count;
    }

    private DateTime Now()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
