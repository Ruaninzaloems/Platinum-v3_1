using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.Accruals;
using Platinum.Leave.Domain.Accruals;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Infrastructure.Persistence.Configurations;
using Platinum.Leave.Infrastructure.Persistence.LeaveRequests;

namespace Platinum.Leave.Infrastructure.Persistence.Accruals;

// dbo.Leave_AccrualRun and dbo.Leave_AccrualRunLine (docs/database/18-leave-accruals.sql), and read-only views of the
// EMS payroll run tables. Nothing in EMS is written.

internal sealed class AccrualRunRow
{
    public int Id { get; set; }

    public int PeriodId { get; set; }

    public int CycleId { get; set; }

    public DateOnly PeriodStartDate { get; set; }

    public DateOnly PeriodEndDate { get; set; }

    public DateTime? EmsProcessedDate { get; set; }

    public byte Status { get; set; }

    public DateTime DetectedAt { get; set; }

    public DateTime? StartedAt { get; set; }

    public int? StartedBy { get; set; }

    public DateTime? CompletedAt { get; set; }

    public int EmployeeCount { get; set; }

    public int PostedLineCount { get; set; }

    public int SkippedLineCount { get; set; }

    public int FailedLineCount { get; set; }

    public string? ErrorMessage { get; set; }

    public int Version { get; set; }
}

internal sealed class AccrualRunLineRow
{
    public int Id { get; set; }

    public int AccrualRunId { get; set; }

    public int EmployeeId { get; set; }

    public int? LeaveTypeId { get; set; }

    public int? LeaveTypeRuleId { get; set; }

    public byte? AccrualKind { get; set; }

    public DateOnly? KeyDate { get; set; }

    public DateOnly? EffectiveDate { get; set; }

    public DateOnly? CycleStartDate { get; set; }

    public byte Outcome { get; set; }

    public byte? SkipReason { get; set; }

    public string? Message { get; set; }

    public byte? ServiceUnit { get; set; }

    public short? ServiceCompleted { get; set; }

    public decimal? AccrualAmount { get; set; }

    public decimal? AccrualPerUnitsWorked { get; set; }

    public decimal? UnitsWorked { get; set; }

    public decimal? ProRataFactor { get; set; }

    public decimal? MaxAccumulation { get; set; }

    public decimal? BalanceBefore { get; set; }

    public decimal? CalculatedUnits { get; set; }

    public decimal? PostedUnits { get; set; }

    public DateTime CreatedDate { get; set; }
}

/// <summary>dbo.Payroll_CyclePeriodDetails (subset, read-only).</summary>
internal sealed class PayrollPeriodRow
{
    public int Id { get; set; }

    public int CycleId { get; set; }

    public int CycleModeId { get; set; }

    public DateTime PeriodStartDate { get; set; }

    public DateTime PeriodEndDate { get; set; }

    public bool? Processed { get; set; }

    public DateTime? ProcessedDate { get; set; }
}

/// <summary>dbo.Payroll_PayrollRun_History_Employees (subset, read-only): the employees paid in each final run.</summary>
internal sealed class PayrollRunEmployeeRow
{
    public int EmployeeId { get; set; }

    public int PeriodId { get; set; }

    public int CycleModeId { get; set; }
}

/// <summary>dbo.Payroll_WageTransaction (subset, read-only): wages captured for rate-based employees.</summary>
internal sealed class WageTransactionRow
{
    public int Id { get; set; }

    public int SalaryHeadId { get; set; }

    public int EmployeeId { get; set; }

    /// <summary>Hours (Rate Per Hour), days (Rate Per Day) or a Rand amount (Captured Value).</summary>
    public decimal Unit { get; set; }

    public bool Processed { get; set; }

    public int? ProcessedOnPeriodId { get; set; }

    public bool IsApproved { get; set; }

    public bool Enabled { get; set; }
}

internal sealed class WageTransactionRowConfiguration : IEntityTypeConfiguration<WageTransactionRow>
{
    public void Configure(EntityTypeBuilder<WageTransactionRow> builder)
    {
        builder.ToTable("Payroll_WageTransaction", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.Unit).HasPrecision(18, 2);
    }
}

/// <summary>dbo.Const_Cycle (subset, read-only).</summary>
internal sealed class PayrollCycleRow
{
    public int Id { get; set; }

    public string Description { get; set; } = string.Empty;
}

internal sealed class AccrualRunRowConfiguration : IEntityTypeConfiguration<AccrualRunRow>
{
    public void Configure(EntityTypeBuilder<AccrualRunRow> builder)
    {
        builder.ToTable("Leave_AccrualRun", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.ErrorMessage).HasMaxLength(2000);
        builder.Property(row => row.DetectedAt).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(row => row.StartedAt).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(row => row.CompletedAt).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(row => row.EmsProcessedDate).HasPrecision(0);
    }
}

internal sealed class AccrualRunLineRowConfiguration : IEntityTypeConfiguration<AccrualRunLineRow>
{
    public void Configure(EntityTypeBuilder<AccrualRunLineRow> builder)
    {
        builder.ToTable("Leave_AccrualRunLine", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Message).HasMaxLength(500);
        foreach (var amount in new[] { nameof(AccrualRunLineRow.AccrualAmount), nameof(AccrualRunLineRow.AccrualPerUnitsWorked), nameof(AccrualRunLineRow.UnitsWorked),
                     nameof(AccrualRunLineRow.MaxAccumulation), nameof(AccrualRunLineRow.BalanceBefore), nameof(AccrualRunLineRow.CalculatedUnits), nameof(AccrualRunLineRow.PostedUnits) })
        {
            builder.Property(amount).HasPrecision(18, 4);
        }

        builder.Property(row => row.ProRataFactor).HasPrecision(9, 6);
        builder.Property(row => row.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required).ValueGeneratedOnAdd();
    }
}

internal sealed class PayrollPeriodRowConfiguration : IEntityTypeConfiguration<PayrollPeriodRow>
{
    public void Configure(EntityTypeBuilder<PayrollPeriodRow> builder)
    {
        builder.ToTable("Payroll_CyclePeriodDetails", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("Period_ID").ValueGeneratedNever();
        builder.Property(row => row.CycleId).HasColumnName("CycleID");
        builder.Property(row => row.CycleModeId).HasColumnName("CycleModeID");
    }
}

internal sealed class PayrollRunEmployeeRowConfiguration : IEntityTypeConfiguration<PayrollRunEmployeeRow>
{
    public void Configure(EntityTypeBuilder<PayrollRunEmployeeRow> builder)
    {
        builder.ToTable("Payroll_PayrollRun_History_Employees", "dbo");
        builder.HasNoKey();
        builder.Property(row => row.EmployeeId).HasColumnName("Employee_ID");
        builder.Property(row => row.PeriodId).HasColumnName("Period_ID");
        builder.Property(row => row.CycleModeId).HasColumnName("CycleModeID");
    }
}

internal sealed class PayrollCycleRowConfiguration : IEntityTypeConfiguration<PayrollCycleRow>
{
    public void Configure(EntityTypeBuilder<PayrollCycleRow> builder)
    {
        builder.ToTable("Const_Cycle", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("Cycle_ID").ValueGeneratedNever();
        builder.Property(row => row.Description).HasColumnName("CycleDesc").IsUnicode(false).IsRequired();
    }
}

/// <summary>EMS payroll runs (read-only). Only Normal-mode (CycleModeID 1) periods count: ad hoc runs never accrue (V3 §A1).</summary>
internal sealed class PayrollRunReader(PlatinumLeaveDbContext dbContext) : IPayrollRunReader
{
    private const int NormalMode = 1;

    public async Task<IReadOnlyList<PayrollFinalRun>> GetFinalRunsAsync(DateOnly periodEndFrom, CancellationToken cancellationToken)
    {
        var from = periodEndFrom.ToDateTime(TimeOnly.MinValue);
        // Processed = 1 alone is not proof of a final run: generating a payroll year's periods mid-year
        // (Payroll_CyclePeriodMonthlyCycle_sp) also marks the past periods processed. The final run
        // (Payroll_UpdateOtherFinalRunTables) writes the employees it paid before it sets the flag, so require both.
        var paid = dbContext.Set<PayrollRunEmployeeRow>().AsNoTracking();
        var rows = await dbContext.Set<PayrollPeriodRow>().AsNoTracking()
            .Where(p => p.CycleModeId == NormalMode && p.Processed == true && p.PeriodEndDate >= from
                && paid.Any(e => e.PeriodId == p.Id && e.CycleModeId == NormalMode))
            .ToListAsync(cancellationToken);
        return [.. rows.Select(p => new PayrollFinalRun(p.Id, p.CycleId, DateOnly.FromDateTime(p.PeriodStartDate), DateOnly.FromDateTime(p.PeriodEndDate), p.ProcessedDate))];
    }

    public async Task<IReadOnlyList<int>> GetPaidEmployeesAsync(int periodId, CancellationToken cancellationToken) =>
        await dbContext.Set<PayrollRunEmployeeRow>().AsNoTracking()
            .Where(row => row.PeriodId == periodId && row.CycleModeId == NormalMode)
            .Select(row => row.EmployeeId)
            .Distinct()
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<int, string>> GetCycleNamesAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<PayrollCycleRow>().AsNoTracking().ToDictionaryAsync(row => row.Id, row => row.Description.Trim(), cancellationToken);

    public async Task<IReadOnlyDictionary<int, IReadOnlyDictionary<int, decimal>>> GetWorkedUnitsAsync(int periodId, CancellationToken cancellationToken)
    {
        // The rows the final run paid (Payroll_UpdateOtherFinalRunTables marks them); unprocessed, rejected and
        // disabled rows are ignored.
        var rows = await dbContext.Set<WageTransactionRow>().AsNoTracking()
            .Where(row => row.Processed && row.ProcessedOnPeriodId == periodId && row.IsApproved && row.Enabled)
            .GroupBy(row => new { row.EmployeeId, row.SalaryHeadId })
            .Select(group => new { group.Key.EmployeeId, group.Key.SalaryHeadId, Units = group.Sum(row => row.Unit) })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(row => row.EmployeeId).ToDictionary(
            group => group.Key,
            group => (IReadOnlyDictionary<int, decimal>)group.ToDictionary(row => row.SalaryHeadId, row => row.Units));
    }

    public async Task<IReadOnlyDictionary<int, SalaryBasis>> GetSalaryBasesAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(employeeIds);
        var ids = employeeIds.Distinct().ToList();
        var rows = await dbContext.Set<Employees.EmployeeRow>().AsNoTracking()
            .Where(row => ids.Contains(row.Id) && row.SalaryBasedOn >= (int)SalaryBasis.RatePerHour && row.SalaryBasedOn <= (int)SalaryBasis.CapturedValue)
            .Select(row => new { row.Id, row.SalaryBasedOn })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.Id, row => (SalaryBasis)row.SalaryBasedOn!.Value);
    }
}

internal sealed class AccrualRunRepository(PlatinumLeaveDbContext dbContext, TimeProvider timeProvider) : IAccrualRunRepository
{
    private static readonly byte[] Done = [(byte)AccrualOutcome.Posted, (byte)AccrualOutcome.Capped];

    public async Task<IReadOnlyList<AccrualRun>> GetRunsAsync(CancellationToken cancellationToken) =>
        [.. (await dbContext.Set<AccrualRunRow>().AsNoTracking().ToListAsync(cancellationToken)).Select(ToRun)];

    public async Task<AccrualRun?> GetRunAsync(int id, CancellationToken cancellationToken) =>
        await dbContext.Set<AccrualRunRow>().AsNoTracking().FirstOrDefaultAsync(row => row.Id == id, cancellationToken) is { } row ? ToRun(row) : null;

    public async Task<int> AddDetectedAsync(IReadOnlyList<PayrollFinalRun> runs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var known = (await dbContext.Set<AccrualRunRow>().AsNoTracking().Select(row => row.PeriodId).ToListAsync(cancellationToken)).ToHashSet();
        var added = runs.Where(run => !known.Contains(run.PeriodId)).Select(run => new AccrualRunRow
        {
            PeriodId = run.PeriodId,
            CycleId = run.CycleId,
            PeriodStartDate = run.PeriodStart,
            PeriodEndDate = run.PeriodEnd,
            EmsProcessedDate = run.ProcessedDate,
            Status = (byte)AccrualRunStatus.Detected,
            DetectedAt = Now(),
            Version = 1,
        }).ToList();
        if (added.Count == 0)
        {
            return 0;
        }

        dbContext.Set<AccrualRunRow>().AddRange(added);
        try
        {
            await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
        }
        catch (Application.Abstractions.UniqueConstraintViolationException)
        {
            // Another API instance recorded the same period at the same moment: it is recorded either way.
            dbContext.ChangeTracker.Clear();
            return 0;
        }

        dbContext.ChangeTracker.Clear();
        return added.Count;
    }

    public async Task<bool> TryStartAsync(int runId, int version, int? userId, DateTime now, CancellationToken cancellationToken) =>
        await dbContext.Set<AccrualRunRow>()
            .Where(row => row.Id == runId && row.Version == version)
            .ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Status, (byte)AccrualRunStatus.Processing)
                .SetProperty(row => row.StartedAt, now)
                .SetProperty(row => row.StartedBy, userId)
                .SetProperty(row => row.CompletedAt, (DateTime?)null)
                .SetProperty(row => row.ErrorMessage, (string?)null)
                .SetProperty(row => row.Version, row => row.Version + 1),
                cancellationToken) == 1;

    public async Task FinishAsync(int runId, AccrualRunStatus status, int employeeCount, string? errorMessage, DateTime now, CancellationToken cancellationToken)
    {
        var counts = await dbContext.Set<AccrualRunLineRow>().AsNoTracking()
            .Where(line => line.AccrualRunId == runId)
            .GroupBy(line => line.Outcome)
            .Select(group => new { Outcome = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Outcome, row => row.Count, cancellationToken);
        var completed = status is AccrualRunStatus.Completed or AccrualRunStatus.CompletedWithErrors;
        await dbContext.Set<AccrualRunRow>()
            .Where(row => row.Id == runId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Status, (byte)status)
                .SetProperty(row => row.CompletedAt, completed ? now : null)
                .SetProperty(row => row.EmployeeCount, employeeCount)
                .SetProperty(row => row.PostedLineCount, counts.GetValueOrDefault((byte)AccrualOutcome.Posted) + counts.GetValueOrDefault((byte)AccrualOutcome.Capped))
                .SetProperty(row => row.SkippedLineCount, counts.GetValueOrDefault((byte)AccrualOutcome.Skipped))
                .SetProperty(row => row.FailedLineCount, counts.GetValueOrDefault((byte)AccrualOutcome.Failed))
                .SetProperty(row => row.ErrorMessage, errorMessage)
                .SetProperty(row => row.Version, row => row.Version + 1),
                cancellationToken);
    }

    public async Task DeleteUnpostedLinesAsync(int runId, CancellationToken cancellationToken) =>
        await dbContext.Set<AccrualRunLineRow>()
            .Where(line => line.AccrualRunId == runId && !Done.Contains(line.Outcome))
            .ExecuteDeleteAsync(cancellationToken);

    public async Task<IReadOnlyList<StoredAccrualLine>> GetLinesAsync(int runId, CancellationToken cancellationToken) =>
        [.. (await dbContext.Set<AccrualRunLineRow>().AsNoTracking().Where(line => line.AccrualRunId == runId).ToListAsync(cancellationToken))
            .Select(row => new StoredAccrualLine(row.Id, row.AccrualRunId, ToLine(row)))];

    public async Task<IReadOnlySet<AccrualKey>> GetAccruedKeysAsync(int employeeId, CancellationToken cancellationToken) =>
        (await dbContext.Set<AccrualRunLineRow>().AsNoTracking()
            .Where(line => line.EmployeeId == employeeId && Done.Contains(line.Outcome) && line.LeaveTypeRuleId != null)
            .Select(line => new { line.LeaveTypeRuleId, line.AccrualKind, line.KeyDate })
            .ToListAsync(cancellationToken))
        .Select(key => new AccrualKey(key.LeaveTypeRuleId!.Value, (AccrualInterval)key.AccrualKind!.Value, key.KeyDate!.Value))
        .ToHashSet();

    public async Task<IReadOnlyDictionary<int, decimal>> GetRuleBalancesAsync(int employeeId, DateOnly asOf, CancellationToken cancellationToken) =>
        await dbContext.Set<LedgerEntryRow>().AsNoTracking()
            .Where(entry => entry.EmployeeId == employeeId && entry.EffectiveDate <= asOf)
            .GroupBy(entry => entry.LeaveTypeRuleId)
            .Select(group => new { RuleId = group.Key, Units = group.Sum(entry => entry.Units) })
            .ToDictionaryAsync(row => row.RuleId, row => row.Units, cancellationToken);

    public async Task<int> AddLineAsync(int runId, AccrualLine line, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(line);
        var row = new AccrualRunLineRow
        {
            AccrualRunId = runId,
            EmployeeId = line.EmployeeId,
            LeaveTypeId = line.LeaveTypeId,
            LeaveTypeRuleId = line.LeaveTypeRuleId,
            AccrualKind = (byte?)line.Kind,
            KeyDate = line.KeyDate,
            EffectiveDate = line.EffectiveDate,
            CycleStartDate = line.CycleStartDate,
            Outcome = (byte)line.Outcome,
            SkipReason = (byte?)line.SkipReason,
            Message = line.Message,
            ServiceUnit = (byte?)line.ServiceUnit,
            ServiceCompleted = (short?)line.ServiceCompleted,
            AccrualAmount = line.AccrualAmount,
            AccrualPerUnitsWorked = line.AccrualPerUnitsWorked,
            UnitsWorked = line.UnitsWorked,
            ProRataFactor = line.ProRataFactor,
            MaxAccumulation = line.MaxAccumulation,
            BalanceBefore = line.BalanceBefore,
            CalculatedUnits = line.CalculatedUnits,
            PostedUnits = line.PostedUnits,
        };
        dbContext.Set<AccrualRunLineRow>().Add(row);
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

    private static AccrualRun ToRun(AccrualRunRow row) => new(
        row.Id, row.PeriodId, row.CycleId, row.PeriodStartDate, row.PeriodEndDate, row.EmsProcessedDate, (AccrualRunStatus)row.Status,
        row.DetectedAt, row.StartedAt, row.StartedBy, row.CompletedAt, row.EmployeeCount, row.PostedLineCount, row.SkippedLineCount,
        row.FailedLineCount, row.ErrorMessage, row.Version);

    private static AccrualLine ToLine(AccrualRunLineRow row) => new(
        row.EmployeeId, row.LeaveTypeId, row.LeaveTypeRuleId, (AccrualInterval?)row.AccrualKind, row.KeyDate, row.EffectiveDate, row.CycleStartDate,
        (AccrualOutcome)row.Outcome, (AccrualSkipReason?)row.SkipReason, row.Message ?? string.Empty, (ServiceUnit?)row.ServiceUnit, row.ServiceCompleted,
        row.AccrualAmount, row.AccrualPerUnitsWorked, row.ProRataFactor, row.MaxAccumulation, row.BalanceBefore, row.CalculatedUnits, row.PostedUnits,
        row.UnitsWorked);

    private DateTime Now()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
