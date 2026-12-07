using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Infrastructure.Persistence.Configurations;
using Platinum.Leave.Infrastructure.Persistence.LeaveRequests;

namespace Platinum.Leave.Infrastructure.Persistence.Employees;

// dbo.Leave_EmployeeCycleStart and its history (docs/database/24-leave-employee-cycle-starts.sql; no EF migrations).

/// <summary>dbo.Leave_EmployeeCycleStart.</summary>
internal sealed class EmployeeCycleStartConfiguration : IEntityTypeConfiguration<EmployeeCycleStart>
{
    public void Configure(EntityTypeBuilder<EmployeeCycleStart> builder)
    {
        builder.ToTable("Leave_EmployeeCycleStart", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedOnAdd();
        builder.Ignore(row => row.Version);

        builder.HasOne<EmployeeRow>().WithMany().HasForeignKey(row => row.EmployeeId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<LeaveType>().WithMany().HasForeignKey(row => row.LeaveTypeId).OnDelete(DeleteBehavior.NoAction);

        builder.Property(row => row.Source).HasConversion<byte>();
        builder.Property(row => row.Status).HasConversion<byte>();
        builder.Property(row => row.Reason).HasMaxLength(500).IsRequired();
        builder.Property(row => row.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(row => row.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

/// <summary>dbo.Leave_EmployeeCycleStartHistory (insert-only snapshots).</summary>
internal sealed class EmployeeCycleStartHistoryConfiguration : IEntityTypeConfiguration<EmployeeCycleStartHistory>
{
    public void Configure(EntityTypeBuilder<EmployeeCycleStartHistory> builder)
    {
        builder.ToTable("Leave_EmployeeCycleStartHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();
        builder.HasOne<EmployeeCycleStart>().WithMany().HasForeignKey(history => history.EmployeeCycleStartId).OnDelete(DeleteBehavior.NoAction);

        builder.Property(history => history.ChangeType).HasConversion<byte>();
        builder.Property(history => history.Source).HasConversion<byte>();
        builder.Property(history => history.Status).HasConversion<byte>();
        builder.Property(history => history.Reason).HasMaxLength(500).IsRequired();
        builder.Property(history => history.ChangeReason).HasMaxLength(500);
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

internal sealed class EmployeeCycleStartRepository(PlatinumLeaveDbContext dbContext) : IEmployeeCycleStartRepository
{
    public async Task<IReadOnlyList<EmployeeCycleStartHistory>> GetHistoryAsync(int employeeId, CancellationToken cancellationToken) =>
        await dbContext.Set<EmployeeCycleStartHistory>()
            .AsNoTracking()
            .Where(history => history.EmployeeId == employeeId)
            .OrderBy(history => history.ChangedDate).ThenBy(history => history.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<int, DateOnly>> LastCyclePostingsAsync(int employeeId, CancellationToken cancellationToken)
    {
        // Accrual-run and cycle-end entries depend on the cycles; reversed ones count too (they were posted).
        var kinds = new[] { (byte)Domain.Ledger.LedgerSourceKind.AccrualRun, (byte)Domain.Ledger.LedgerSourceKind.CycleEnd };
        var latest = await dbContext.Set<LedgerEntryRow>()
            .AsNoTracking()
            .Where(entry => entry.EmployeeId == employeeId && kinds.Contains(entry.SourceKind))
            .GroupBy(entry => entry.LeaveTypeId)
            .Select(g => new { LeaveTypeId = g.Key, Latest = g.Max(entry => entry.EffectiveDate) })
            .ToListAsync(cancellationToken);
        return latest.ToDictionary(row => row.LeaveTypeId, row => row.Latest);
    }

    public async Task InsertAsync(EmployeeCycleStart row, CancellationToken cancellationToken)
    {
        dbContext.Set<EmployeeCycleStart>().Add(row);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<bool> TryUpdateAsync(EmployeeCycleStart updated, EmployeeCycleStart expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updated);
        ArgumentNullException.ThrowIfNull(expected);

        var rows = dbContext.Set<EmployeeCycleStart>().Where(x => x.Id == expected.Id && x.EmployeeId == expected.EmployeeId);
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
                .SetProperty(x => x.Reason, updated.Reason)
                .SetProperty(x => x.Status, updated.Status)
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

    public async Task AddHistoryAsync(EmployeeCycleStartHistory history, CancellationToken cancellationToken)
    {
        dbContext.Set<EmployeeCycleStartHistory>().Add(history);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }
}
