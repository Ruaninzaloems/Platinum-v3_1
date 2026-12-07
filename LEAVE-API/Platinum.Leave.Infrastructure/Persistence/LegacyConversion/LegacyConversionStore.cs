using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.Configuration.LegacyConversion;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Infrastructure.Persistence.LegacyConversion;

/// <summary>
/// Reads the legacy EMS leave configuration tables (never written) for the one-off conversion, and checks whether V2
/// Leave Types or Leave Schemes exist.
/// </summary>
internal sealed class LegacyConversionStore(PlatinumLeaveDbContext dbContext) : ILegacyConversionStore
{
    public async Task<LegacyLeaveConfiguration> ReadLegacyAsync(CancellationToken cancellationToken)
    {
        var absenceTypes = await dbContext.Set<LegacyAbsenceTypeRow>().AsNoTracking().ToListAsync(cancellationToken);
        var priorities = await dbContext.Set<LegacyAbsencePriorityRow>().AsNoTracking().ToListAsync(cancellationToken);
        var leaveTypes = await dbContext.Set<LegacyLeaveTypeRow>().AsNoTracking().ToListAsync(cancellationToken);
        var details = await dbContext.Set<LegacyLeaveTypeDetailRow>().AsNoTracking().ToListAsync(cancellationToken);
        var schemes = await dbContext.Set<LegacyLeaveSchemeRow>().AsNoTracking().ToListAsync(cancellationToken);
        var links = await dbContext.Set<LegacySchemeLinkRow>().AsNoTracking().ToListAsync(cancellationToken);

        return new LegacyLeaveConfiguration(
            [.. absenceTypes.Select(row => new LegacyAbsenceType(row.Id, row.Name, row.LeaveClassificationId, row.LeaveBase, Date(row.StartDate), Date(row.EndDate)))],
            [.. priorities.Select(row => new LegacyAbsencePriority(row.Id, row.AbsenceTypeId, row.LeaveTypeId, row.DeductionOrder, Date(row.StartDate), Date(row.EndDate)))],
            [.. leaveTypes.Select(row => new LegacyLeaveType(
                row.Id,
                row.Description,
                row.ShortName,
                row.Enabled,
                Date(row.StartDate),
                Date(row.EndDate),
                row.CyclePeriodIdStart,
                Date(row.CycleStartDate),
                row.CycleEnd,
                row.NegativeBalanceAllowed,
                row.NegativeLeave,
                row.Encash,
                row.MinRedemption,
                row.MaxRedemption,
                row.EncashOnTerminate,
                row.BalanceOnPayslip))],
            [.. details.Select(row => new LegacyLeaveTypeDetail(
                row.Id,
                row.LeaveTypeId,
                row.SequenceNo,
                row.Enabled,
                row.AccrualDays,
                row.MaxAccumulation,
                row.Forfeit,
                row.ExtentionDays,
                row.Commitment,
                row.LeaveBalanceForAdditionalLeave,
                row.AdditionalLeave,
                row.LeavePayout,
                row.CompulsoryDays,
                row.PeriodStart,
                row.PeriodEnd,
                row.PeriodIndicator,
                row.AccrualInverval,
                row.NoOfDays,
                Date(row.StartDate),
                Date(row.EndDate)))],
            [.. schemes.Select(row => new LegacyLeaveScheme(row.Id, row.Name, row.Enabled, Date(row.StartDate), Date(row.EndDate), row.ConditionOfServiceId))],
            [.. links.Select(row => new LegacySchemeLink(row.Id, row.LeaveSchemeId, row.LeaveTypeId, row.Enabled))]);
    }

    public async Task<bool> V2ConfigurationExistsAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<LeaveType>().AnyAsync(cancellationToken)
        || await dbContext.Set<LeaveScheme>().AnyAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<int, int?>> ReadEmployeeSchemesAsync(CancellationToken cancellationToken)
    {
        // dbo.Payroll_Employee is already mapped (EmployeeRow) without this column, so it is read with a plain query.
        var rows = await dbContext.Database
            .SqlQuery<LegacyEmployeeSchemeRow>($"SELECT Employee_ID AS EmployeeId, LeaveSchemeID AS LeaveSchemeId FROM dbo.Payroll_Employee")
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.EmployeeId, row => row.LeaveSchemeId);
    }

    public async Task<IReadOnlyList<LegacyBalance>> ReadBalancesAsync(DateOnly openingDate, CancellationToken cancellationToken)
    {
        // dbo.Payroll_LeaveRegister_Legacy's opening-balance calculation, read only (the procedure first UPDATEs
        // Payroll_EmployeeCalander.Leave for leave taken; here the leave's own range plays that part).
        var open = openingDate.ToDateTime(TimeOnly.MinValue);
        var rows = await dbContext.Database.SqlQuery<LegacyBalanceRow>($"""
            WITH tx AS (
                SELECT Transaction_ID, EmployeeID, LeaveTypeID, StartDate, EndDate, Value, NumberOfDaysRequested
                FROM dbo.Payroll_EmployeeLeaveTransactions
                WHERE LeaveStatusID = 3 AND Enabled = 1 AND StartDate < {open}),
            reg AS (
                SELECT EmployeeID, LeaveTypeID, CAST(Value AS decimal(18, 4)) AS Units
                FROM tx WHERE StartDate = EndDate
                UNION ALL
                SELECT tx.EmployeeID, tx.LeaveTypeID, CAST(ROUND((ABS(tx.Value) / tx.NumberOfDaysRequested) * -1, 2) AS decimal(18, 4))
                FROM tx
                JOIN dbo.Payroll_EmployeeCalander cal
                  ON cal.EmployeeID = tx.EmployeeID AND cal.Date >= tx.StartDate AND cal.Date <= tx.EndDate
                WHERE tx.StartDate <> tx.EndDate AND cal.Date < {open} AND cal.Shift = 1 AND cal.PublicH = 0
                  AND ISNULL(tx.NumberOfDaysRequested, 0) <> 0),
            byRegister AS (SELECT EmployeeID, LeaveTypeID, SUM(Units) AS Units FROM reg GROUP BY EmployeeID, LeaveTypeID),
            byStart AS (SELECT EmployeeID, LeaveTypeID, SUM(CAST(Value AS decimal(18, 4))) AS Units FROM tx GROUP BY EmployeeID, LeaveTypeID)
            SELECT s.EmployeeID AS EmployeeId,
                   s.LeaveTypeID AS LegacyLeaveTypeId,
                   CAST(ISNULL(r.Units, 0) AS decimal(18, 4)) AS RegisterUnits,
                   s.Units AS StartDateUnits,
                   lt.LeaveClassificationID AS LeaveClassificationId
            FROM byStart s
            LEFT JOIN byRegister r ON r.EmployeeID = s.EmployeeID AND r.LeaveTypeID = s.LeaveTypeID
            LEFT JOIN dbo.Const_LeaveType lt ON lt.LeaveType_ID = s.LeaveTypeID
            """).ToListAsync(cancellationToken);

        return [.. rows.Select(row => new LegacyBalance(row.EmployeeId, row.LegacyLeaveTypeId, row.RegisterUnits, row.StartDateUnits, row.LeaveClassificationId))];
    }

    public async Task<IReadOnlyList<ExistingOpeningBalance>> ReadLiveOpeningBalancesAsync(CancellationToken cancellationToken)
    {
        // The statuses LeaveAdjustmentRepository.FindLiveOpeningBalanceAsync treats as live.
        LeaveRequestStatus[] live = [LeaveRequestStatus.Draft, LeaveRequestStatus.Submitted, LeaveRequestStatus.Approved, LeaveRequestStatus.CancellationRequested];
        var rows = await dbContext.Set<LeaveAdjustment>()
            .AsNoTracking()
            .Where(a => a.AdjustmentType == LeaveAdjustmentType.OpeningBalance && live.Contains(a.Status))
            .Select(a => new { a.Id, a.EmployeeId, a.LeaveTypeRuleId })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new ExistingOpeningBalance(r.EmployeeId, r.LeaveTypeRuleId, $"LA-{r.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}"))];
    }

    private static DateOnly? Date(DateTime? value) => value is DateTime date ? DateOnly.FromDateTime(date) : null;
}

/// <summary>One legacy balance (raw query result of <see cref="LegacyConversionStore.ReadBalancesAsync"/>).</summary>
internal sealed class LegacyBalanceRow
{
    public int EmployeeId { get; set; }

    public int LegacyLeaveTypeId { get; set; }

    public decimal RegisterUnits { get; set; }

    public decimal StartDateUnits { get; set; }

    public int? LeaveClassificationId { get; set; }
}

/// <summary>dbo.Payroll_Employee.LeaveSchemeID (raw query result).</summary>
internal sealed class LegacyEmployeeSchemeRow
{
    public int EmployeeId { get; set; }

    public int? LeaveSchemeId { get; set; }
}

// ----- Read-only rows of the legacy EMS tables (every column nullable: EMS databases differ) ------------------------

/// <summary>dbo.Const_AbsenceType.</summary>
internal sealed class LegacyAbsenceTypeRow
{
    public int Id { get; set; }

    public string? Name { get; set; }

    public int? LeaveClassificationId { get; set; }

    public int? LeaveBase { get; set; }

    public DateTime? StartDate { get; set; }

    public DateTime? EndDate { get; set; }
}

/// <summary>dbo.Payroll_AbsencePriority.</summary>
internal sealed class LegacyAbsencePriorityRow
{
    public int Id { get; set; }

    public int? AbsenceTypeId { get; set; }

    public int? LeaveTypeId { get; set; }

    public int? DeductionOrder { get; set; }

    public DateTime? StartDate { get; set; }

    public DateTime? EndDate { get; set; }
}

/// <summary>dbo.Const_LeaveType (legacy; the header of a V2 rule).</summary>
internal sealed class LegacyLeaveTypeRow
{
    public int Id { get; set; }

    public string? Description { get; set; }

    public string? ShortName { get; set; }

    public bool? Enabled { get; set; }

    public DateTime? StartDate { get; set; }

    public DateTime? EndDate { get; set; }

    public DateTime? CycleStartDate { get; set; }

    public int? CyclePeriodIdStart { get; set; }

    public int? CycleEnd { get; set; }

    public bool? NegativeBalanceAllowed { get; set; }

    public int? NegativeLeave { get; set; }

    public bool? Encash { get; set; }

    public int? MinRedemption { get; set; }

    public int? MaxRedemption { get; set; }

    public bool? EncashOnTerminate { get; set; }

    public bool? BalanceOnPayslip { get; set; }
}

/// <summary>dbo.Const_LeaveTypeDetails (legacy column names kept, including their spelling).</summary>
internal sealed class LegacyLeaveTypeDetailRow
{
    public int Id { get; set; }

    public int? LeaveTypeId { get; set; }

    public int? SequenceNo { get; set; }

    public bool? Enabled { get; set; }

    public decimal? AccrualDays { get; set; }

    public int? MaxAccumulation { get; set; }

    public bool? Forfeit { get; set; }

    public int? ExtentionDays { get; set; }

    public bool? Commitment { get; set; }

    public int? LeaveBalanceForAdditionalLeave { get; set; }

    public int? AdditionalLeave { get; set; }

    public int? LeavePayout { get; set; }

    public int? CompulsoryDays { get; set; }

    public int? PeriodStart { get; set; }

    public int? PeriodEnd { get; set; }

    public int? PeriodIndicator { get; set; }

    public int? AccrualInverval { get; set; }

    public int? NoOfDays { get; set; }

    public DateTime? StartDate { get; set; }

    public DateTime? EndDate { get; set; }
}

/// <summary>dbo.Const_LeaveScheme.</summary>
internal sealed class LegacyLeaveSchemeRow
{
    public int Id { get; set; }

    public string? Name { get; set; }

    public bool? Enabled { get; set; }

    public DateTime? StartDate { get; set; }

    public DateTime? EndDate { get; set; }

    public int? ConditionOfServiceId { get; set; }
}

/// <summary>dbo.Const_LeaveSchemeTypeDetails; LeaveTypeId holds an Absence Type id.</summary>
internal sealed class LegacySchemeLinkRow
{
    public int Id { get; set; }

    public int? LeaveSchemeId { get; set; }

    public int? LeaveTypeId { get; set; }

    public bool? Enabled { get; set; }
}

internal sealed class LegacyAbsenceTypeRowConfiguration : IEntityTypeConfiguration<LegacyAbsenceTypeRow>
{
    public void Configure(EntityTypeBuilder<LegacyAbsenceTypeRow> builder)
    {
        builder.ToTable("Const_AbsenceType", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("AbsenceType_ID").ValueGeneratedNever();
        builder.Property(row => row.Name).HasColumnName("AbsenceType").HasMaxLength(100);
        builder.Property(row => row.LeaveClassificationId).HasColumnName("LeaveClassificationID");
        builder.Property(row => row.StartDate).HasColumnType("datetime");
        builder.Property(row => row.EndDate).HasColumnType("datetime");
    }
}

internal sealed class LegacyAbsencePriorityRowConfiguration : IEntityTypeConfiguration<LegacyAbsencePriorityRow>
{
    public void Configure(EntityTypeBuilder<LegacyAbsencePriorityRow> builder)
    {
        builder.ToTable("Payroll_AbsencePriority", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("AbsencePriority_ID").ValueGeneratedNever();
        builder.Property(row => row.AbsenceTypeId).HasColumnName("AbsenceTypeID");
        builder.Property(row => row.LeaveTypeId).HasColumnName("LeaveTypeID");
        builder.Property(row => row.StartDate).HasColumnType("datetime");
        builder.Property(row => row.EndDate).HasColumnType("datetime");
    }
}

internal sealed class LegacyLeaveTypeRowConfiguration : IEntityTypeConfiguration<LegacyLeaveTypeRow>
{
    public void Configure(EntityTypeBuilder<LegacyLeaveTypeRow> builder)
    {
        builder.ToTable("Const_LeaveType", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("LeaveType_ID").ValueGeneratedNever();
        builder.Property(row => row.Description).HasColumnName("LeaveTypeDesc").HasMaxLength(500);
        builder.Property(row => row.ShortName).HasColumnName("LeaveType").HasMaxLength(50);
        builder.Property(row => row.StartDate).HasColumnType("datetime");
        builder.Property(row => row.EndDate).HasColumnType("datetime");
        builder.Property(row => row.CycleStartDate).HasColumnType("datetime");
        builder.Property(row => row.CyclePeriodIdStart).HasColumnName("CyclePeriodIDStart");
    }
}

internal sealed class LegacyLeaveTypeDetailRowConfiguration : IEntityTypeConfiguration<LegacyLeaveTypeDetailRow>
{
    public void Configure(EntityTypeBuilder<LegacyLeaveTypeDetailRow> builder)
    {
        builder.ToTable("Const_LeaveTypeDetails", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("LeaveTypeDetailsId").ValueGeneratedNever();
        builder.Property(row => row.AccrualDays).HasPrecision(18, 2);
        builder.Property(row => row.StartDate).HasColumnType("datetime");
        builder.Property(row => row.EndDate).HasColumnType("datetime");
    }
}

internal sealed class LegacyLeaveSchemeRowConfiguration : IEntityTypeConfiguration<LegacyLeaveSchemeRow>
{
    public void Configure(EntityTypeBuilder<LegacyLeaveSchemeRow> builder)
    {
        builder.ToTable("Const_LeaveScheme", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("LeaveScheme_ID").ValueGeneratedNever();
        builder.Property(row => row.Name).HasColumnName("LeaveSchemeDesc").HasMaxLength(200).IsUnicode(false);
        builder.Property(row => row.StartDate).HasColumnType("datetime");
        builder.Property(row => row.EndDate).HasColumnType("datetime");
        builder.Property(row => row.ConditionOfServiceId).HasColumnName("ConditionOfServiceID");
    }
}

internal sealed class LegacySchemeLinkRowConfiguration : IEntityTypeConfiguration<LegacySchemeLinkRow>
{
    public void Configure(EntityTypeBuilder<LegacySchemeLinkRow> builder)
    {
        builder.ToTable("Const_LeaveSchemeTypeDetails", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("Detail_ID").ValueGeneratedNever();
    }
}
