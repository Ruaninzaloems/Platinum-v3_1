using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Application.PositionApprovals;
using Platinum.Leave.Domain.PositionApprovals;
using Platinum.Leave.Infrastructure.Persistence.Configurations;
using Platinum.Leave.Infrastructure.Persistence.Employees;

namespace Platinum.Leave.Infrastructure.Persistence.PositionApprovals;

// ---- Shared tables (owned by Overtime; no EF migrations, schema differs between municipalities) -------------------

/// <summary>
/// dbo.Payroll_PositionApprovalConfig: the "anchor" row of a superior or acted-into position. Leave only reads the
/// Overtime flags and only ever INSERTS rows (with every flag off); the flags, position and description are marked so
/// that EF throws if anything tries to update them.
/// </summary>
internal sealed class ApprovalConfigRow
{
    public Guid Id { get; set; }

    public string PositionId { get; set; } = string.Empty;

    public string PositionDescription { get; set; } = string.Empty;

    public bool IsOvertimeRecommender { get; set; }

    public bool IsOvertimeApprover { get; set; }

    public bool IsDepartmentExcessOvertimeApprover { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public string? UpdatedBy { get; set; }
}

/// <summary>dbo.Payroll_PositionReportingRelationship: ReportsToPositionId holds the SUBORDINATE of the anchor's position.</summary>
internal sealed class ReportingRelationshipRow
{
    public Guid Id { get; set; }

    public Guid PositionApprovalConfigId { get; set; }

    public string ReportsToPositionId { get; set; } = string.Empty;

    public string ReportsToPositionDescription { get; set; } = string.Empty;

    public DateTime StartDate { get; set; }

    public DateTime? EndDate { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>dbo.Payroll_TemporaryActingAppointment (EndDate NOT NULL; 9999-12-31 = open-ended).</summary>
internal sealed class ActingAppointmentRow
{
    public Guid Id { get; set; }

    public Guid PositionApprovalConfigId { get; set; }

    public string ActingEmployeeId { get; set; } = string.Empty;

    public string ActingEmployeeName { get; set; } = string.Empty;

    public string ActingInPositionId { get; set; } = string.Empty;

    public string ActingInPositionDescription { get; set; } = string.Empty;

    public DateTime StartDate { get; set; }

    public DateTime EndDate { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>A column of INFORMATION_SCHEMA.COLUMNS.</summary>
internal sealed class SharedColumnRow
{
    public string TableName { get; set; } = string.Empty;

    public string ColumnName { get; set; } = string.Empty;

    public string DataType { get; set; } = string.Empty;

    public int? MaxLength { get; set; }

    public bool IsNullable { get; set; }

    public bool HasDefault { get; set; }
}

internal sealed class ApprovalConfigRowConfiguration : IEntityTypeConfiguration<ApprovalConfigRow>
{
    public void Configure(EntityTypeBuilder<ApprovalConfigRow> builder)
    {
        builder.ToTable(SharedSchemaCheck.AnchorTable, "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.PositionId).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(row => row.PositionDescription).HasMaxLength(500).IsUnicode(false).IsRequired();
        builder.Property(row => row.UpdatedBy).HasMaxLength(200).IsUnicode(false);

        // Overtime's approval configuration: never updated by Leave.
        foreach (var protectedProperty in new[]
                 {
                     nameof(ApprovalConfigRow.PositionId), nameof(ApprovalConfigRow.PositionDescription),
                     nameof(ApprovalConfigRow.IsOvertimeRecommender), nameof(ApprovalConfigRow.IsOvertimeApprover),
                     nameof(ApprovalConfigRow.IsDepartmentExcessOvertimeApprover),
                 })
        {
            builder.Property(protectedProperty).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        }
    }
}

internal sealed class ReportingRelationshipRowConfiguration : IEntityTypeConfiguration<ReportingRelationshipRow>
{
    public void Configure(EntityTypeBuilder<ReportingRelationshipRow> builder)
    {
        builder.ToTable(SharedSchemaCheck.ReportingTable, "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.ReportsToPositionId).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(row => row.ReportsToPositionDescription).HasMaxLength(500).IsUnicode(false).IsRequired();
    }
}

internal sealed class ActingAppointmentRowConfiguration : IEntityTypeConfiguration<ActingAppointmentRow>
{
    public void Configure(EntityTypeBuilder<ActingAppointmentRow> builder)
    {
        builder.ToTable(SharedSchemaCheck.ActingTable, "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.ActingEmployeeId).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(row => row.ActingEmployeeName).HasMaxLength(300).IsUnicode(false).IsRequired();
        builder.Property(row => row.ActingInPositionId).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(row => row.ActingInPositionDescription).HasMaxLength(500).IsUnicode(false).IsRequired();
    }
}

// ---- Leave-owned tables (docs/database/11-leave-position-approval-roles.sql) ------------------------------------

/// <summary>dbo.Leave_PositionApprovalRole. Concurrency is the repository's conditional UPDATE on Version.</summary>
internal sealed class PositionApprovalRoleConfiguration : IEntityTypeConfiguration<PositionApprovalRole>
{
    public void Configure(EntityTypeBuilder<PositionApprovalRole> builder)
    {
        builder.ToTable("Leave_PositionApprovalRole", "dbo");
        builder.HasKey(role => role.PositionId);
        builder.Property(role => role.PositionId).ValueGeneratedNever();
        builder.HasOne<PositionRow>().WithMany().HasForeignKey(role => role.PositionId).OnDelete(DeleteBehavior.NoAction);
        builder.Property(role => role.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(role => role.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

internal sealed class PositionApprovalRoleHistoryConfiguration : IEntityTypeConfiguration<PositionApprovalRoleHistory>
{
    public void Configure(EntityTypeBuilder<PositionApprovalRoleHistory> builder)
    {
        builder.ToTable("Leave_PositionApprovalRoleHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

internal sealed class MasterApproverHistoryConfiguration : IEntityTypeConfiguration<MasterApproverHistory>
{
    public void Configure(EntityTypeBuilder<MasterApproverHistory> builder)
    {
        builder.ToTable("Leave_MasterApproverHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

internal sealed class PositionStructureChangeConfiguration : IEntityTypeConfiguration<PositionStructureChange>
{
    public void Configure(EntityTypeBuilder<PositionStructureChange> builder)
    {
        builder.ToTable("Leave_PositionStructureChange", "dbo");
        builder.HasKey(change => change.Id);
        builder.Property(change => change.Id).ValueGeneratedOnAdd();
        builder.Property(change => change.ItemKind).HasConversion<byte>();
        builder.Property(change => change.ChangeType).HasConversion<byte>();
        builder.Property(change => change.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

/// <summary>
/// Makes Leave's changes to the shared position structure run one at a time: an exclusive, transaction-owned
/// sp_getapplock (the same pattern as the entitlement lock; PostgreSQL would use pg_advisory_xact_lock here).
/// </summary>
internal sealed class SqlPositionStructureLock(PlatinumLeaveDbContext dbContext)
{
    public const string Resource = "Platinum.Leave.PositionStructure";

    public Task AcquireAsync(CancellationToken cancellationToken) =>
        SqlApplicationLock.AcquireAsync(dbContext, Resource, "position structure", cancellationToken);
}

/// <summary>
/// An exclusive, transaction-owned sp_getapplock: 0 (granted) or 1 (granted after waiting); negative values mean not
/// granted (-1 timeout, -2 cancelled, -3 deadlock victim, -999 error). SQL Server specific; PostgreSQL would use
/// pg_advisory_xact_lock here.
/// </summary>
internal static class SqlApplicationLock
{
    private const int LockTimeoutMilliseconds = 15_000;

    public static async Task AcquireAsync(PlatinumLeaveDbContext dbContext, string resource, string description, CancellationToken cancellationToken, bool shared = false)
    {
        var transaction = dbContext.Database.CurrentTransaction
            ?? throw new InvalidOperationException($"The {description} lock must be taken inside a transaction.");

        await using var command = dbContext.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText =
            "DECLARE @result int; " +
            "EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = @mode, @LockOwner = N'Transaction', @LockTimeout = @timeout; " +
            "SELECT @result;";
        command.Parameters.Add(new SqlParameter("@resource", SqlDbType.NVarChar, 255) { Value = resource });
        command.Parameters.Add(new SqlParameter("@timeout", SqlDbType.Int) { Value = LockTimeoutMilliseconds });
        command.Parameters.Add(new SqlParameter("@mode", SqlDbType.NVarChar, 32) { Value = shared ? "Shared" : "Exclusive" });

        var result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        if (result < 0)
        {
            throw new ConfigurationLockUnavailableException(resource, result,
                $"The {description} lock was not granted (sp_getapplock result {result.ToString(CultureInfo.InvariantCulture)}).");
        }
    }
}

/// <summary>
/// The Leave approval roles and the shared position structure. Shared rows are changed one row at a time: an insert,
/// or an UPDATE/DELETE whose WHERE repeats the Id and the dates that were read, so a row Overtime rewrote in the
/// meantime (new Id) or changed is never touched. Overtime's approval flags are never written.
/// </summary>
internal sealed class PositionApprovalRepository(PlatinumLeaveDbContext dbContext, SqlPositionStructureLock structureLock)
    : IPositionApprovalRepository
{
    public async Task<IReadOnlyList<PositionInfo>> GetPositionsAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<PositionRow>().AsNoTracking()
            .Select(p => new PositionInfo(p.Id, p.Code, p.Description, p.DepartmentId, p.DivisionId, p.EmployeeId, p.Enabled, p.Status))
            .ToListAsync(cancellationToken);

    public Task<PositionInfo?> GetPositionAsync(int positionId, CancellationToken cancellationToken) =>
        dbContext.Set<PositionRow>().AsNoTracking()
            .Where(p => p.Id == positionId)
            .Select(p => new PositionInfo(p.Id, p.Code, p.Description, p.DepartmentId, p.DivisionId, p.EmployeeId, p.Enabled, p.Status))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<OrganisationUnit>> GetDepartmentsAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<DepartmentRow>().AsNoTracking()
            .OrderBy(row => row.Name)
            .Select(row => new OrganisationUnit(row.Id, row.Name, row.Code, null, row.Enabled))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<OrganisationUnit>> GetDivisionsAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<DivisionRow>().AsNoTracking()
            .OrderBy(row => row.Name)
            .Select(row => new OrganisationUnit(row.Id, row.Name, row.Code, row.DepartmentId, row.Enabled))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<EmployeeInfo>> GetEmployeesAsync(CancellationToken cancellationToken) =>
        [.. (await dbContext.Set<EmployeeRow>().AsNoTracking()
                .Select(e => new { e.Id, e.EmpCode, e.FirstName, e.Surname, e.JoiningDate, e.EndDate })
                .ToListAsync(cancellationToken))
            .Select(e => ToEmployee(e.Id, e.EmpCode, e.FirstName, e.Surname, e.JoiningDate, e.EndDate))];

    public async Task<EmployeeInfo?> GetEmployeeAsync(int employeeId, CancellationToken cancellationToken)
    {
        var e = await dbContext.Set<EmployeeRow>().AsNoTracking()
            .Where(row => row.Id == employeeId)
            .Select(row => new { row.Id, row.EmpCode, row.FirstName, row.Surname, row.JoiningDate, row.EndDate })
            .FirstOrDefaultAsync(cancellationToken);
        return e is null ? null : ToEmployee(e.Id, e.EmpCode, e.FirstName, e.Surname, e.JoiningDate, e.EndDate);
    }

    public async Task<SharedSchemaStatus> GetSharedSchemaStatusAsync(CancellationToken cancellationToken)
    {
        // INFORMATION_SCHEMA is standard SQL (also in PostgreSQL); only the bit casts are SQL Server syntax.
        var columns = await dbContext.Database.SqlQueryRaw<SharedColumnRow>(
                "SELECT TABLE_NAME AS TableName, COLUMN_NAME AS ColumnName, DATA_TYPE AS DataType, " +
                "CHARACTER_MAXIMUM_LENGTH AS MaxLength, " +
                "CAST(CASE WHEN IS_NULLABLE = 'YES' THEN 1 ELSE 0 END AS bit) AS IsNullable, " +
                "CAST(CASE WHEN COLUMN_DEFAULT IS NULL THEN 0 ELSE 1 END AS bit) AS HasDefault " +
                "FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = 'dbo' AND TABLE_NAME IN ({0}, {1}, {2})",
                SharedSchemaCheck.AnchorTable, SharedSchemaCheck.ReportingTable, SharedSchemaCheck.ActingTable)
            .ToListAsync(cancellationToken);
        return SharedSchemaCheck.Evaluate(columns.Select(c =>
            new SharedColumn(c.TableName, c.ColumnName, c.DataType, c.MaxLength, c.IsNullable, c.HasDefault)));
    }

    public async Task<SharedStructure> GetSharedStructureAsync(SharedSchemaStatus schema, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (!schema.HasTable(SharedSchemaCheck.AnchorTable))
        {
            return SharedStructure.Empty;
        }

        var configs = await dbContext.Set<ApprovalConfigRow>().AsNoTracking().ToListAsync(cancellationToken);
        var relationships = schema.HasTable(SharedSchemaCheck.ReportingTable)
            ? await dbContext.Set<ReportingRelationshipRow>().AsNoTracking().ToListAsync(cancellationToken)
            : [];
        var acting = schema.HasTable(SharedSchemaCheck.ActingTable)
            ? await dbContext.Set<ActingAppointmentRow>().AsNoTracking().ToListAsync(cancellationToken)
            : [];
        return Interpret(configs, relationships, acting);
    }

    /// <summary>Turns the raw shared rows into the model; rows Leave cannot interpret are reported, never changed.</summary>
    internal static SharedStructure Interpret(
        IReadOnlyList<ApprovalConfigRow> configs,
        IReadOnlyList<ReportingRelationshipRow> relationships,
        IReadOnlyList<ActingAppointmentRow> acting)
    {
        var unreadable = new List<UnreadableSharedRow>();
        var anchors = new Dictionary<Guid, ApprovalAnchor>();
        foreach (var config in configs)
        {
            if (TryId(config.PositionId) is int positionId)
            {
                anchors[config.Id] = new ApprovalAnchor(config.Id, positionId, config.IsOvertimeRecommender, config.IsOvertimeApprover,
                    config.IsDepartmentExcessOvertimeApprover);
            }
            else
            {
                unreadable.Add(new UnreadableSharedRow(StructureItemKind.Anchor, config.Id,
                    $"Position approval configuration \"{config.PositionDescription}\" has position id \"{config.PositionId}\", which is not a Payroll position number."));
            }
        }

        var lines = new List<ReportingLine>();
        foreach (var row in relationships)
        {
            if (!anchors.TryGetValue(row.PositionApprovalConfigId, out var anchor))
            {
                continue; // under an unreadable anchor (already reported)
            }

            if (TryId(row.ReportsToPositionId) is not int subordinate)
            {
                unreadable.Add(new UnreadableSharedRow(StructureItemKind.ReportingLine, row.Id,
                    $"A reporting line under position {anchor.PositionId.ToString(CultureInfo.InvariantCulture)} names subordinate \"{row.ReportsToPositionId}\", which is not a Payroll position number."));
                continue;
            }

            lines.Add(new ReportingLine(row.Id, anchor.Id, anchor.PositionId, subordinate,
                SharedDates.ToDate(row.StartDate), SharedDates.ToEndDate(row.EndDate), row.StartDate, row.EndDate));
        }

        var appointments = new List<ActingAppointment>();
        foreach (var row in acting)
        {
            if (!anchors.TryGetValue(row.PositionApprovalConfigId, out var anchor))
            {
                continue;
            }

            if (TryId(row.ActingEmployeeId) is not int employeeId)
            {
                unreadable.Add(new UnreadableSharedRow(StructureItemKind.ActingAppointment, row.Id,
                    $"An acting appointment in position {anchor.PositionId.ToString(CultureInfo.InvariantCulture)} names employee \"{row.ActingEmployeeId}\", which is not an employee number."));
                continue;
            }

            if (TryId(row.ActingInPositionId) != anchor.PositionId)
            {
                unreadable.Add(new UnreadableSharedRow(StructureItemKind.ActingAppointment, row.Id,
                    $"The acting appointment of {row.ActingEmployeeName} is stored under position {anchor.PositionId.ToString(CultureInfo.InvariantCulture)} but names position \"{row.ActingInPositionId}\"."));
                continue;
            }

            appointments.Add(new ActingAppointment(row.Id, anchor.Id, anchor.PositionId, employeeId, row.ActingEmployeeName,
                SharedDates.ToDate(row.StartDate), SharedDates.ToEndDate(row.EndDate), row.StartDate, row.EndDate));
        }

        return new SharedStructure([.. anchors.Values], lines, appointments, unreadable);
    }

    public async Task<IReadOnlyList<PositionApprovalRole>> GetRolesAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<PositionApprovalRole>().AsNoTracking().ToListAsync(cancellationToken);

    public Task<PositionApprovalRole?> GetRoleAsync(int positionId, CancellationToken cancellationToken) =>
        dbContext.Set<PositionApprovalRole>().AsNoTracking().FirstOrDefaultAsync(role => role.PositionId == positionId, cancellationToken);

    public async Task<IReadOnlyList<PositionApprovalRoleHistory>> GetRoleHistoryAsync(int positionId, CancellationToken cancellationToken) =>
        await dbContext.Set<PositionApprovalRoleHistory>().AsNoTracking()
            .Where(history => history.PositionId == positionId)
            .OrderBy(history => history.ChangedDate).ThenBy(history => history.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PositionStructureChange>> GetStructureChangesAsync(int? positionId, CancellationToken cancellationToken) =>
        await dbContext.Set<PositionStructureChange>().AsNoTracking()
            .Where(change => positionId == null || change.PositionId == positionId || change.SubordinatePositionId == positionId)
            .OrderBy(change => change.Id)
            .ToListAsync(cancellationToken);

    public async Task<int?> GetMasterApproverPositionIdAsync(CancellationToken cancellationToken) =>
        await dbContext.LeaveSetups.AsNoTracking()
            .OrderBy(setup => setup.Id)
            .Select(setup => setup.MasterApproverPositionId)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, bool lockStructure, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(work);

        // Join a transaction the caller already started (e.g. a test that rolls everything back).
        if (dbContext.Database.CurrentTransaction is not null)
        {
            if (lockStructure)
            {
                await structureLock.AcquireAsync(cancellationToken);
            }

            return await work();
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        if (lockStructure)
        {
            await structureLock.AcquireAsync(cancellationToken);
        }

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

    public async Task InsertRoleAsync(PositionApprovalRole role, CancellationToken cancellationToken)
    {
        dbContext.Set<PositionApprovalRole>().Add(role);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<bool> TryUpdateRoleAsync(PositionApprovalRole updated, int expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updated);

        var affected = await dbContext.Set<PositionApprovalRole>()
            .Where(role => role.PositionId == updated.PositionId && role.Version == expectedVersion)
            .ExecuteUpdateAsync(set => set
                .SetProperty(role => role.IsRecommender, updated.IsRecommender)
                .SetProperty(role => role.IsApprover, updated.IsApprover)
                .SetProperty(role => role.Version, updated.Version)
                .SetProperty(role => role.ModifiedBy, updated.ModifiedBy)
                .SetProperty(role => role.ModifiedDate, updated.ModifiedDate),
                cancellationToken);
        return affected == 1;
    }

    public async Task AddRoleHistoryAsync(PositionApprovalRoleHistory history, CancellationToken cancellationToken)
    {
        dbContext.Set<PositionApprovalRoleHistory>().Add(history);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<Guid> InsertAnchorAsync(PositionInfo position, int userId, DateTime utcNow, SharedSchemaStatus schema, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(schema);

        var row = new ApprovalConfigRow
        {
            Id = Guid.NewGuid(),
            PositionId = position.Id.ToString(CultureInfo.InvariantCulture),
            PositionDescription = Fit(position.Description, schema.LengthOf(SharedSchemaCheck.AnchorTable, "PositionDescription", 500)),
            IsOvertimeRecommender = false,
            IsOvertimeApprover = false,
            IsDepartmentExcessOvertimeApprover = false,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
            UpdatedBy = userId.ToString(CultureInfo.InvariantCulture),
        };
        dbContext.Set<ApprovalConfigRow>().Add(row);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
        return row.Id;
    }

    public async Task InsertReportingLineAsync(
        Guid anchorId,
        NewReportingLine line,
        PositionInfo subordinate,
        DateTime utcNow,
        SharedSchemaStatus schema,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(subordinate);
        ArgumentNullException.ThrowIfNull(schema);

        dbContext.Set<ReportingRelationshipRow>().Add(new ReportingRelationshipRow
        {
            Id = Guid.NewGuid(),
            PositionApprovalConfigId = anchorId,
            ReportsToPositionId = line.SubordinatePositionId.ToString(CultureInfo.InvariantCulture),
            ReportsToPositionDescription = Fit(subordinate.Description, schema.LengthOf(SharedSchemaCheck.ReportingTable, "ReportsToPositionDescription", 500)),
            StartDate = SharedDates.ToStored(line.StartDate),
            EndDate = line.EndDate is DateOnly end ? SharedDates.ToStored(end) : null,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        });
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<bool> TryEndReportingLineAsync(ReportingLine line, DateOnly? endDate, DateTime utcNow, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(line);

        DateTime? stored = endDate is DateOnly end ? SharedDates.ToStored(end) : null;
        var affected = await Unchanged(line).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.EndDate, stored)
                .SetProperty(row => row.UpdatedAt, utcNow),
            cancellationToken);
        return affected == 1;
    }

    public async Task<bool> TryDeleteReportingLineAsync(ReportingLine line, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(line);
        return await Unchanged(line).ExecuteDeleteAsync(cancellationToken) == 1;
    }

    public async Task InsertActingAsync(
        Guid anchorId,
        PositionInfo position,
        EmployeeInfo employee,
        DateOnly startDate,
        DateOnly? endDate,
        DateTime utcNow,
        SharedSchemaStatus schema,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(employee);
        ArgumentNullException.ThrowIfNull(schema);

        dbContext.Set<ActingAppointmentRow>().Add(new ActingAppointmentRow
        {
            Id = Guid.NewGuid(),
            PositionApprovalConfigId = anchorId,
            ActingEmployeeId = employee.Id.ToString(CultureInfo.InvariantCulture),
            ActingEmployeeName = Fit(employee.FullName, schema.LengthOf(SharedSchemaCheck.ActingTable, "ActingEmployeeName", 300)),
            ActingInPositionId = position.Id.ToString(CultureInfo.InvariantCulture),
            ActingInPositionDescription = Fit(position.Description, schema.LengthOf(SharedSchemaCheck.ActingTable, "ActingInPositionDescription", 500)),
            StartDate = SharedDates.ToStored(startDate),
            EndDate = SharedDates.ToStored(endDate ?? SharedDates.OpenEnd),
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        });
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    public async Task<bool> TryEndActingAsync(ActingAppointment appointment, DateOnly? endDate, DateTime utcNow, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(appointment);

        var stored = SharedDates.ToStored(endDate ?? SharedDates.OpenEnd);
        var affected = await Unchanged(appointment).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.EndDate, stored)
                .SetProperty(row => row.UpdatedAt, utcNow),
            cancellationToken);
        return affected == 1;
    }

    public async Task<bool> TryDeleteActingAsync(ActingAppointment appointment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(appointment);
        return await Unchanged(appointment).ExecuteDeleteAsync(cancellationToken) == 1;
    }

    public async Task AddStructureChangesAsync(IReadOnlyList<PositionStructureChange> changes, CancellationToken cancellationToken)
    {
        dbContext.Set<PositionStructureChange>().AddRange(changes);
        await DbExceptionTranslator.SaveChangesAsync(dbContext, cancellationToken);
    }

    /// <summary>The line's row, only while it still has the Id and stored dates that were read.</summary>
    private IQueryable<ReportingRelationshipRow> Unchanged(ReportingLine line)
    {
        var rows = dbContext.Set<ReportingRelationshipRow>()
            .Where(row => row.Id == line.RowId && row.PositionApprovalConfigId == line.AnchorId && row.StartDate == line.StoredStartDate);
        return line.StoredEndDate is DateTime end
            ? rows.Where(row => row.EndDate == end)
            : rows.Where(row => row.EndDate == null);
    }

    private IQueryable<ActingAppointmentRow> Unchanged(ActingAppointment appointment)
    {
        var start = appointment.StoredStartDate;
        var end = appointment.StoredEndDate;
        return dbContext.Set<ActingAppointmentRow>()
            .Where(row => row.Id == appointment.RowId && row.PositionApprovalConfigId == appointment.AnchorId
                && row.StartDate == start && row.EndDate == end);
    }

    private static EmployeeInfo ToEmployee(int id, string? empCode, string firstName, string surname, DateTime? joining, DateTime? end) =>
        new(id, empCode, $"{firstName} {surname}".Trim(),
            joining is DateTime j ? DateOnly.FromDateTime(j) : null,
            end is DateTime e ? DateOnly.FromDateTime(e) : null);

    private static int? TryId(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    private static string Fit(string text, int length) => text.Length <= length ? text : text[..length];
}
