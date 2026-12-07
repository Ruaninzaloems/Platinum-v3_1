using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.PositionApprovals;

namespace Platinum.Leave.Application.PositionApprovals;

/// <summary>A dbo.Payroll_Position row as Leave needs it.</summary>
/// <param name="IncumbentEmployeeId">Payroll_Position.EmployeeID: the permanent incumbent (null or 0 = vacant).</param>
/// <param name="Status">Payroll_PositionStatus_sys: 1 Vacant, 2 Occupied, 3 Obsolete.</param>
public sealed record PositionInfo(
    int Id,
    string? Code,
    string Description,
    int DepartmentId,
    int? DivisionId,
    int? IncumbentEmployeeId,
    bool Enabled,
    int? Status)
{
    public const int ObsoleteStatus = 3;

    /// <summary>Enabled and not obsolete: may get Leave roles, reporting lines and acting appointments.</summary>
    public bool IsActive => Enabled && Status != ObsoleteStatus;
}

/// <summary>A dbo.Payroll_Employee row as Leave needs it.</summary>
public sealed record EmployeeInfo(int Id, string? EmpCode, string FullName, DateOnly? JoiningDate, DateOnly? EndDate)
{
    /// <summary>Employment follows the joining and end dates (Payroll_Employee.Enabled does not reflect termination).</summary>
    public bool IsEmployedOn(DateOnly date) => (JoiningDate is null || JoiningDate <= date) && (EndDate is null || EndDate >= date);
}

/// <summary>A column of a shared table as found in INFORMATION_SCHEMA.COLUMNS.</summary>
public sealed record SharedColumn(string Table, string Column, string DataType, int? MaxLength, bool IsNullable, bool HasDefault);

/// <summary>
/// Whether Leave can safely write the shared tables in this database. The tables differ between municipalities
/// (varchar or nvarchar, constraints), so Leave checks the columns it writes before it changes anything; when they do
/// not match, the configuration stays readable and editing is switched off.
/// </summary>
public sealed record SharedSchemaStatus(
    bool CanEdit,
    IReadOnlyList<string> Problems,
    IReadOnlySet<string> MissingTables,
    IReadOnlyDictionary<string, int> TextLengths)
{
    public bool HasTable(string table) => !MissingTables.Contains(table);

    /// <summary>The column's maximum length (for trimming snapshot descriptions), or <paramref name="fallback"/>.</summary>
    public int LengthOf(string table, string column, int fallback) =>
        TextLengths.TryGetValue($"{table}.{column}", out var length) && length > 0 ? length : fallback;
}

/// <summary>
/// The Leave approval roles, the shared reporting lines and acting appointments, and the Leave log of changes to them.
/// Shared rows are written row by row: inserts, and conditional updates or deletes that apply only while the row still
/// has the values that were read. Overtime's approval flags are never written.
/// </summary>
public interface IPositionApprovalRepository
{
    Task<IReadOnlyList<PositionInfo>> GetPositionsAsync(CancellationToken cancellationToken);

    Task<PositionInfo?> GetPositionAsync(int positionId, CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganisationUnit>> GetDepartmentsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganisationUnit>> GetDivisionsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<EmployeeInfo>> GetEmployeesAsync(CancellationToken cancellationToken);

    Task<EmployeeInfo?> GetEmployeeAsync(int employeeId, CancellationToken cancellationToken);

    Task<SharedSchemaStatus> GetSharedSchemaStatusAsync(CancellationToken cancellationToken);

    /// <summary>The shared rows; tables the schema status reports missing are read as empty.</summary>
    Task<SharedStructure> GetSharedStructureAsync(SharedSchemaStatus schema, CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionApprovalRole>> GetRolesAsync(CancellationToken cancellationToken);

    Task<PositionApprovalRole?> GetRoleAsync(int positionId, CancellationToken cancellationToken);

    /// <summary>Oldest first.</summary>
    Task<IReadOnlyList<PositionApprovalRoleHistory>> GetRoleHistoryAsync(int positionId, CancellationToken cancellationToken);

    /// <summary>Leave's changes to the shared rows (all when <paramref name="positionId"/> is null), oldest first.</summary>
    Task<IReadOnlyList<PositionStructureChange>> GetStructureChangesAsync(int? positionId, CancellationToken cancellationToken);

    /// <summary>dbo.Payroll_LeaveSetup.MasterApproverPositionId.</summary>
    Task<int?> GetMasterApproverPositionIdAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction, committing only when it succeeds. With
    /// <paramref name="lockStructure"/> the transaction first takes the exclusive lock that makes Leave's changes to the
    /// shared rows run one at a time (throws ConfigurationLockUnavailableException when it is not granted).
    /// </summary>
    Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, bool lockStructure, CancellationToken cancellationToken)
        where T : class;

    /// <summary>Throws UniqueConstraintViolationException when the position already has a role row.</summary>
    Task InsertRoleAsync(PositionApprovalRole role, CancellationToken cancellationToken);

    /// <summary>Writes <paramref name="updated"/> only while the row still has <paramref name="expectedVersion"/>.</summary>
    Task<bool> TryUpdateRoleAsync(PositionApprovalRole updated, int expectedVersion, CancellationToken cancellationToken);

    Task AddRoleHistoryAsync(PositionApprovalRoleHistory history, CancellationToken cancellationToken);

    /// <summary>Inserts a dbo.Payroll_PositionApprovalConfig row with every Overtime flag off; returns its Id.</summary>
    Task<Guid> InsertAnchorAsync(PositionInfo position, int userId, DateTime utcNow, SharedSchemaStatus schema, CancellationToken cancellationToken);

    Task InsertReportingLineAsync(Guid anchorId, NewReportingLine line, PositionInfo subordinate, DateTime utcNow, SharedSchemaStatus schema, CancellationToken cancellationToken);

    /// <summary>Sets the end of <paramref name="line"/> only while its row still has the values that were read.</summary>
    Task<bool> TryEndReportingLineAsync(ReportingLine line, DateOnly? endDate, DateTime utcNow, CancellationToken cancellationToken);

    /// <summary>Deletes <paramref name="line"/>'s row only while it still has the values that were read.</summary>
    Task<bool> TryDeleteReportingLineAsync(ReportingLine line, CancellationToken cancellationToken);

    Task InsertActingAsync(
        Guid anchorId,
        PositionInfo position,
        EmployeeInfo employee,
        DateOnly startDate,
        DateOnly? endDate,
        DateTime utcNow,
        SharedSchemaStatus schema,
        CancellationToken cancellationToken);

    Task<bool> TryEndActingAsync(ActingAppointment appointment, DateOnly? endDate, DateTime utcNow, CancellationToken cancellationToken);

    Task<bool> TryDeleteActingAsync(ActingAppointment appointment, CancellationToken cancellationToken);

    Task AddStructureChangesAsync(IReadOnlyList<PositionStructureChange> changes, CancellationToken cancellationToken);
}

/// <summary>Checks the shared tables' columns against what Leave reads and writes.</summary>
public static class SharedSchemaCheck
{
    public const string AnchorTable = "Payroll_PositionApprovalConfig";
    public const string ReportingTable = "Payroll_PositionReportingRelationship";
    public const string ActingTable = "Payroll_TemporaryActingAppointment";

    // Room for any Payroll_Position.Position_ID / Payroll_Employee.Employee_ID (int) as text.
    private const int MinimumIdLength = 11;

    private static readonly string[] GuidTypes = ["uniqueidentifier", "uuid"];
    private static readonly string[] TextTypes = ["varchar", "nvarchar", "character varying", "text"];
    private static readonly string[] DateTimeTypes = ["datetime2", "datetime", "timestamp without time zone", "timestamp"];
    private static readonly string[] BitTypes = ["bit", "boolean"];

    private enum Kind
    {
        Guid,
        Id,
        Text,
        DateTime,
        Bit,
    }

    private static readonly Dictionary<string, (string Column, Kind Kind, bool MustBeNullable)[]> Expected = new(StringComparer.OrdinalIgnoreCase)
    {
        [AnchorTable] =
        [
            ("Id", Kind.Guid, false), ("PositionId", Kind.Id, false), ("PositionDescription", Kind.Text, false),
            ("IsOvertimeRecommender", Kind.Bit, false), ("IsOvertimeApprover", Kind.Bit, false),
            ("IsDepartmentExcessOvertimeApprover", Kind.Bit, false), ("CreatedAt", Kind.DateTime, false),
            ("UpdatedAt", Kind.DateTime, false), ("UpdatedBy", Kind.Text, false),
        ],
        [ReportingTable] =
        [
            ("Id", Kind.Guid, false), ("PositionApprovalConfigId", Kind.Guid, false), ("ReportsToPositionId", Kind.Id, false),
            ("ReportsToPositionDescription", Kind.Text, false), ("StartDate", Kind.DateTime, false),
            ("EndDate", Kind.DateTime, true), ("CreatedAt", Kind.DateTime, false), ("UpdatedAt", Kind.DateTime, false),
        ],
        [ActingTable] =
        [
            ("Id", Kind.Guid, false), ("PositionApprovalConfigId", Kind.Guid, false), ("ActingEmployeeId", Kind.Id, false),
            ("ActingEmployeeName", Kind.Text, false), ("ActingInPositionId", Kind.Id, false),
            ("ActingInPositionDescription", Kind.Text, false), ("StartDate", Kind.DateTime, false),
            ("EndDate", Kind.DateTime, false), ("CreatedAt", Kind.DateTime, false), ("UpdatedAt", Kind.DateTime, false),
        ],
    };

    public static IReadOnlyCollection<string> Tables => Expected.Keys;

    public static SharedSchemaStatus Evaluate(IEnumerable<SharedColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);

        var byTable = columns
            .GroupBy(column => column.Table, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToDictionary(c => c.Column, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lengths = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var (table, expected) in Expected)
        {
            if (!byTable.TryGetValue(table, out var found))
            {
                missing.Add(table);
                problems.Add($"Table dbo.{table} was not found.");
                continue;
            }

            foreach (var (name, kind, mustBeNullable) in expected)
            {
                if (!found.TryGetValue(name, out var column))
                {
                    problems.Add($"dbo.{table}.{name} was not found.");
                    continue;
                }

                var type = column.DataType.ToLowerInvariant();
                var typeOk = kind switch
                {
                    Kind.Guid => GuidTypes.Contains(type),
                    Kind.Id or Kind.Text => TextTypes.Contains(type),
                    Kind.DateTime => DateTimeTypes.Contains(type),
                    _ => BitTypes.Contains(type),
                };
                if (!typeOk)
                {
                    problems.Add($"dbo.{table}.{name} has an unexpected type ({column.DataType}).");
                    continue;
                }

                if (kind is Kind.Id or Kind.Text && column.MaxLength is int length && length > 0)
                {
                    lengths[$"{table}.{name}"] = length;
                    if (kind == Kind.Id && length < MinimumIdLength)
                    {
                        problems.Add($"dbo.{table}.{name} is too short for a position or employee id ({length} characters).");
                    }
                }

                if (mustBeNullable && !column.IsNullable)
                {
                    problems.Add($"dbo.{table}.{name} must allow NULL.");
                }
            }

            var known = expected.Select(e => e.Column).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var extra in found.Values.Where(c => !known.Contains(c.Column) && !c.IsNullable && !c.HasDefault))
            {
                problems.Add($"dbo.{table}.{extra.Column} is required but unknown to Leave, so Leave cannot insert rows.");
            }
        }

        return new SharedSchemaStatus(problems.Count == 0, problems, missing, lengths);
    }
}
