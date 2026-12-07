using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.Accruals;
using Platinum.Leave.Domain.Accruals;
using Platinum.Leave.Domain.Ledger;
using Platinum.Leave.Infrastructure.Persistence.Configurations;
using Platinum.Leave.Infrastructure.Persistence.LeaveRequests;

namespace Platinum.Leave.Infrastructure.Persistence.Accruals;

// dbo.Leave_TerminationLine (docs/database/22-leave-terminations.sql).

internal sealed class TerminationLineRow
{
    public int Id { get; set; }

    public int EmployeeId { get; set; }

    public int LeaveTypeId { get; set; }

    public int LeaveTypeRuleId { get; set; }

    public DateOnly TerminationDate { get; set; }

    public byte Outcome { get; set; }

    public decimal BalanceUnits { get; set; }

    public decimal PostedUnits { get; set; }

    public decimal LaterUnits { get; set; }

    public bool EncashOnTermination { get; set; }

    public bool IsCurrent { get; set; }

    public DateTime CreatedAt { get; set; }

    public int CreatedBy { get; set; }

    public DateTime? SupersededAt { get; set; }

    public int? SupersededBy { get; set; }
}

internal sealed class TerminationLineRowConfiguration : IEntityTypeConfiguration<TerminationLineRow>
{
    public void Configure(EntityTypeBuilder<TerminationLineRow> builder)
    {
        builder.ToTable("Leave_TerminationLine", "dbo");
        builder.HasKey(row => row.Id);
        foreach (var amount in new[] { nameof(TerminationLineRow.BalanceUnits), nameof(TerminationLineRow.PostedUnits), nameof(TerminationLineRow.LaterUnits) })
        {
            builder.Property(amount).HasPrecision(18, 4);
        }

        builder.Property(row => row.CreatedAt).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(row => row.SupersededAt).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

internal sealed class TerminationRepository(PlatinumLeaveDbContext dbContext, TimeProvider timeProvider) : ITerminationRepository
{
    public async Task<IReadOnlyList<(int EmployeeId, int LeaveTypeId)>> GetEmployeeLeaveTypesAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(employeeIds);
        var ledger = await dbContext.Set<LedgerEntryRow>().AsNoTracking()
            .Where(entry => employeeIds.Contains(entry.EmployeeId))
            .Select(entry => new { entry.EmployeeId, entry.LeaveTypeId })
            .Distinct()
            .ToListAsync(cancellationToken);
        var lines = await dbContext.Set<TerminationLineRow>().AsNoTracking()
            .Where(line => line.IsCurrent && employeeIds.Contains(line.EmployeeId))
            .Select(line => new { line.EmployeeId, line.LeaveTypeId })
            .Distinct()
            .ToListAsync(cancellationToken);
        return [.. ledger.Concat(lines).Select(p => (p.EmployeeId, p.LeaveTypeId)).Distinct()];
    }

    public async Task<IReadOnlyList<int>> GetEmployeesWithCurrentLinesAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<TerminationLineRow>().AsNoTracking()
            .Where(line => line.IsCurrent)
            .Select(line => line.EmployeeId)
            .Distinct()
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TerminationLedgerRow>> GetLedgerAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(employeeIds);
        return [.. (await dbContext.Set<LedgerEntryRow>().AsNoTracking()
                .Where(entry => employeeIds.Contains(entry.EmployeeId))
                .Select(entry => new { entry.EmployeeId, entry.LeaveTypeId, entry.LeaveTypeRuleId, entry.EffectiveDate, entry.Units, entry.SourceKind })
                .ToListAsync(cancellationToken))
            .Select(row => new TerminationLedgerRow(row.EmployeeId, row.LeaveTypeId,
                new TerminationLedgerEntry(row.LeaveTypeRuleId, row.EffectiveDate, row.Units, (LedgerSourceKind)row.SourceKind)))];
    }

    public async Task<IReadOnlyList<StoredTermination>> GetCurrentAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(employeeIds);
        return [.. (await dbContext.Set<TerminationLineRow>().AsNoTracking()
                .Where(line => line.IsCurrent && employeeIds.Contains(line.EmployeeId))
                .ToListAsync(cancellationToken))
            .Select(ToStored)];
    }

    public async Task<IReadOnlyList<StoredTermination>> GetCurrentFromAsync(DateOnly from, CancellationToken cancellationToken) =>
        [.. (await dbContext.Set<TerminationLineRow>().AsNoTracking()
                .Where(line => line.IsCurrent && line.TerminationDate >= from)
                .OrderByDescending(line => line.TerminationDate)
                .ToListAsync(cancellationToken))
            .Select(ToStored)];

    public async Task<int> AddAsync(int employeeId, TerminationResult result, int userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        var row = new TerminationLineRow
        {
            EmployeeId = employeeId,
            LeaveTypeId = result.LeaveTypeId,
            LeaveTypeRuleId = result.LeaveTypeRuleId,
            TerminationDate = result.TerminationDate,
            Outcome = (byte)result.Outcome,
            BalanceUnits = result.Balance,
            PostedUnits = result.PostedUnits,
            LaterUnits = result.LaterUnits,
            EncashOnTermination = result.EncashOnTermination,
            IsCurrent = true,
            CreatedAt = Now(),
            CreatedBy = userId,
        };
        dbContext.Set<TerminationLineRow>().Add(row);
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
        await dbContext.Set<TerminationLineRow>()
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

    private static StoredTermination ToStored(TerminationLineRow row) => new(
        row.Id,
        row.EmployeeId,
        new TerminationResult(row.LeaveTypeId, row.LeaveTypeRuleId, row.TerminationDate, (TerminationOutcome)row.Outcome, row.BalanceUnits, row.LaterUnits, row.EncashOnTermination),
        row.CreatedAt,
        row.CreatedBy);

    private DateTime Now()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
