using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.Accruals;
using Platinum.Leave.Domain.Accruals;
using Platinum.Leave.Domain.Ledger;
using Platinum.Leave.Infrastructure.Persistence.Configurations;
using Platinum.Leave.Infrastructure.Persistence.LeaveRequests;

namespace Platinum.Leave.Infrastructure.Persistence.Accruals;

// dbo.Leave_CycleEndLine (docs/database/21-leave-cycle-ends.sql).

internal sealed class CycleEndLineRow
{
    public int Id { get; set; }

    public int EmployeeId { get; set; }

    public int LeaveTypeId { get; set; }

    public int LeaveTypeRuleId { get; set; }

    public DateOnly CycleStartDate { get; set; }

    public DateOnly CycleEndDate { get; set; }

    public bool AllowCarryForward { get; set; }

    public decimal? MaxCarryForward { get; set; }

    public short? CarryForwardExpiryDays { get; set; }

    public decimal? CarryForwardBalanceThreshold { get; set; }

    public decimal RemainingUnits { get; set; }

    public decimal CarriedUnits { get; set; }

    public DateOnly? ExpiryDate { get; set; }

    public decimal UsedFromCarriedUnits { get; set; }

    public decimal ForfeitedUnits { get; set; }

    public decimal ExpiredUnits { get; set; }

    public bool IsCurrent { get; set; }

    public DateTime CreatedAt { get; set; }

    public int CreatedBy { get; set; }

    public DateTime? SupersededAt { get; set; }

    public int? SupersededBy { get; set; }
}

internal sealed class CycleEndLineRowConfiguration : IEntityTypeConfiguration<CycleEndLineRow>
{
    public void Configure(EntityTypeBuilder<CycleEndLineRow> builder)
    {
        builder.ToTable("Leave_CycleEndLine", "dbo");
        builder.HasKey(row => row.Id);
        foreach (var amount in new[] { nameof(CycleEndLineRow.MaxCarryForward), nameof(CycleEndLineRow.CarryForwardBalanceThreshold), nameof(CycleEndLineRow.RemainingUnits),
                     nameof(CycleEndLineRow.CarriedUnits), nameof(CycleEndLineRow.UsedFromCarriedUnits), nameof(CycleEndLineRow.ForfeitedUnits), nameof(CycleEndLineRow.ExpiredUnits) })
        {
            builder.Property(amount).HasPrecision(18, 4);
        }

        builder.Property(row => row.CreatedAt).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(row => row.SupersededAt).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

internal sealed class CycleEndRepository(PlatinumLeaveDbContext dbContext, TimeProvider timeProvider) : ICycleEndRepository
{
    private const byte CycleEndSource = (byte)LedgerSourceKind.CycleEnd;

    public async Task<IReadOnlyList<(int EmployeeId, int LeaveTypeId)>> GetEmployeeLeaveTypesAsync(CancellationToken cancellationToken)
    {
        var ledger = await dbContext.Set<LedgerEntryRow>().AsNoTracking()
            .Select(entry => new { entry.EmployeeId, entry.LeaveTypeId })
            .Distinct()
            .ToListAsync(cancellationToken);
        var lines = await dbContext.Set<CycleEndLineRow>().AsNoTracking()
            .Where(line => line.IsCurrent)
            .Select(line => new { line.EmployeeId, line.LeaveTypeId })
            .Distinct()
            .ToListAsync(cancellationToken);
        return [.. ledger.Concat(lines).Select(p => (p.EmployeeId, p.LeaveTypeId)).Distinct()];
    }

    public async Task<IReadOnlyList<CycleEndLedgerRow>> GetLedgerAsync(IReadOnlyCollection<int>? employeeIds, IReadOnlyCollection<int> leaveTypeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(leaveTypeIds);
        var query = dbContext.Set<LedgerEntryRow>().AsNoTracking().Where(entry => leaveTypeIds.Contains(entry.LeaveTypeId));
        if (employeeIds is not null)
        {
            query = query.Where(entry => employeeIds.Contains(entry.EmployeeId));
        }

        return [.. (await query
                .Select(entry => new
                {
                    entry.EmployeeId, entry.LeaveTypeId, entry.LeaveTypeRuleId, entry.EntryType, entry.EffectiveDate, entry.Units, entry.SourceKind,
                    IsReversal = entry.ReversesEntryId != null,
                })
                .ToListAsync(cancellationToken))
            .Select(row => new CycleEndLedgerRow(row.EmployeeId, row.LeaveTypeId,
                new CycleEndLedgerEntry(row.LeaveTypeRuleId, (LedgerEntryType)row.EntryType, row.EffectiveDate, row.Units, row.SourceKind == CycleEndSource,
                    CycleEndLedgerEntry.SchemeChangeOut((LedgerSourceKind)row.SourceKind, (LedgerEntryType)row.EntryType, row.Units, row.IsReversal))))];
    }

    public async Task<IReadOnlyList<StoredCycleEnd>> GetCurrentAsync(IReadOnlyCollection<int>? employeeIds, CancellationToken cancellationToken)
    {
        var query = dbContext.Set<CycleEndLineRow>().AsNoTracking().Where(line => line.IsCurrent);
        if (employeeIds is not null)
        {
            query = query.Where(line => employeeIds.Contains(line.EmployeeId));
        }

        return [.. (await query.ToListAsync(cancellationToken)).Select(ToStored)];
    }

    public async Task<IReadOnlyList<StoredCycleEnd>> GetCurrentEndingFromAsync(DateOnly from, CancellationToken cancellationToken) =>
        [.. (await dbContext.Set<CycleEndLineRow>().AsNoTracking()
                .Where(line => line.IsCurrent && line.CycleEndDate >= from)
                .OrderByDescending(line => line.CycleEndDate)
                .ToListAsync(cancellationToken))
            .Select(ToStored)];

    public async Task<int> AddAsync(int employeeId, CycleEndResult result, int userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        var row = new CycleEndLineRow
        {
            EmployeeId = employeeId,
            LeaveTypeId = result.LeaveTypeId,
            LeaveTypeRuleId = result.LeaveTypeRuleId,
            CycleStartDate = result.CycleStartDate,
            CycleEndDate = result.CycleEndDate,
            AllowCarryForward = result.Settings.AllowCarryForward,
            MaxCarryForward = result.Settings.MaxCarryForward,
            CarryForwardExpiryDays = (short?)result.Settings.CarryForwardExpiryDays,
            CarryForwardBalanceThreshold = result.Settings.CarryForwardBalanceThreshold,
            RemainingUnits = result.Remaining,
            CarriedUnits = result.Carried,
            ExpiryDate = result.ExpiryDate,
            UsedFromCarriedUnits = result.UsedFromCarried,
            ForfeitedUnits = result.Forfeited,
            ExpiredUnits = result.Expired,
            IsCurrent = true,
            CreatedAt = Now(),
            CreatedBy = userId,
        };
        dbContext.Set<CycleEndLineRow>().Add(row);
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

    public async Task SupersedeAsync(int id, int userId, CancellationToken cancellationToken)
    {
        var now = Now();
        await dbContext.Set<CycleEndLineRow>()
            .Where(line => line.Id == id && line.IsCurrent)
            .ExecuteUpdateAsync(set => set
                .SetProperty(line => line.IsCurrent, false)
                .SetProperty(line => line.SupersededAt, now)
                .SetProperty(line => line.SupersededBy, userId), cancellationToken);
    }

    public async Task ExecuteInTransactionAsync(Func<Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);

        // Join a transaction the caller already started (e.g. a test that rolls everything back).
        if (dbContext.Database.CurrentTransaction is not null)
        {
            await work();
            return;
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await work();
            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            // Rows added by a rolled-back attempt must not be saved by the next employee's SaveChanges.
            dbContext.ChangeTracker.Clear();
        }
    }

    private static StoredCycleEnd ToStored(CycleEndLineRow row) => new(
        row.Id,
        row.EmployeeId,
        new CycleEndResult(
            row.LeaveTypeId, row.LeaveTypeRuleId, row.CycleStartDate, row.CycleEndDate,
            new CycleEndSettings(row.AllowCarryForward, row.MaxCarryForward, row.CarryForwardExpiryDays, row.CarryForwardBalanceThreshold),
            row.RemainingUnits, row.CarriedUnits, row.ExpiryDate, row.UsedFromCarriedUnits, row.ForfeitedUnits, row.ExpiredUnits),
        row.IsCurrent,
        row.CreatedAt,
        row.CreatedBy,
        row.SupersededAt);

    private DateTime Now()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
