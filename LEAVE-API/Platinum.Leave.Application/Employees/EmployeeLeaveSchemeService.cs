using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Application.Employees;

/// <summary>
/// The municipality's leave processing version, from AAAA_ConfigSettings KeyName 'LeaveProcessingVersion'.
/// Only the value "V2" (trimmed, any case) means V2; a missing, empty or unrecognised value means legacy.
/// </summary>
public interface ILeaveProcessingModeReader
{
    Task<LeaveProcessingMode> GetAsync(CancellationToken cancellationToken);
}

/// <param name="StoredValue">The raw KeyValue, or null when the key is missing (shown to explain legacy mode).</param>
public sealed record LeaveProcessingMode(bool IsV2, string? StoredValue)
{
    public const string KeyName = "LeaveProcessingVersion";
    public const string V2Value = "V2";

    public static LeaveProcessingMode From(IReadOnlyList<string?> storedValues)
    {
        ArgumentNullException.ThrowIfNull(storedValues);

        // A duplicated key counts as V2 only when every row says V2: anything ambiguous falls back to legacy.
        var isV2 = storedValues.Count > 0
            && storedValues.All(value => string.Equals(value?.Trim(), V2Value, StringComparison.OrdinalIgnoreCase));
        return new LeaveProcessingMode(isV2, storedValues.Count == 0 ? null : string.Join(", ", storedValues.Select(v => v ?? "NULL")));
    }
}

/// <summary>Current employee values from dbo.Payroll_Employee with display names (read-only).</summary>
/// <param name="Shift">The rotation week's daily shifts (Payroll_ShiftRotationDetail → Const_Shift), e.g.
/// "Mon–Fri: Normal Working Hours; Sat–Sun: Day Off". Calendar context only; not a scheme eligibility criterion.</param>
/// <param name="Communication">MethodofCommunication: how the employee is reached (the payslip setup).</param>
/// <param name="EmailAddress">Payroll_Employee.EmailAddress, trimmed; null when blank.</param>
/// <param name="CellNumber">Payroll_Employee.CellNumber, trimmed; null when blank.</param>
public sealed record EmployeeRecord(
    int Id,
    string? EmpCode,
    string FullName,
    DateOnly? JoiningDate,
    DateOnly? EndDate,
    int GenderId,
    string? Gender,
    int? EmployeeTypeId,
    string? EmployeeType,
    int? EmployeeSubtypeId,
    string? EmployeeSubtype,
    int? ConditionOfServiceId,
    string? ConditionOfService,
    string? Shift,
    int? ShiftRotationId,
    string? ShiftRotation,
    int? RotationWeekId,
    string? RotationWeek,
    CommunicationMethods Communication,
    string? EmailAddress,
    string? CellNumber)
{
    public EmployeeFacts Facts => new(Id, JoiningDate, EndDate, ConditionOfServiceId, GenderId);
}

/// <summary>Everything the employee scheme page evaluates, read in one go.</summary>
public sealed record EmployeeLeaveData(
    IReadOnlyList<EmployeeRecord> Employees,
    IReadOnlyList<EmployeeLeaveAssignment> Assignments,
    IReadOnlyList<EmployeeExtraLeaveType> Extras,
    IReadOnlyList<SchemeFacts> Schemes,
    IReadOnlyList<LeaveTypeFacts> LeaveTypes,
    IReadOnlyList<EmployeeCycleStart>? CycleStarts = null)
{
    /// <summary>The Active cycle start dates of one employee per Leave Type (employment change design §6).</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<DateOnly>> CycleStartDatesFor(int employeeId) =>
        CycleStartDates.ByLeaveType(CycleStarts ?? [], employeeId);
}

public interface IEmployeeLeaveDataReader
{
    Task<EmployeeLeaveData> LoadAsync(CancellationToken cancellationToken);

    /// <summary>The same data restricted to one employee (no employee rows when it does not exist).</summary>
    Task<EmployeeLeaveData> LoadForEmployeeAsync(int employeeId, CancellationToken cancellationToken);

    Task<IReadOnlyList<SchemeFacts>> LoadSchemesAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<LeaveTypeFacts>> LoadLeaveTypesAsync(CancellationToken cancellationToken);
}

public sealed record EmployeeLeaveRow(EmployeeRecord Employee, EmployeeLeaveEvaluation Evaluation, string? CurrentScheme);

/// <param name="V2StartDate">Payroll_LeaveSetup.LeaveStartDate; null when not set.</param>
public sealed record EmployeeLeaveOverview(
    LeaveProcessingMode Mode,
    DateOnly? V2StartDate,
    DateOnly Today,
    IReadOnlyList<EmployeeLeaveRow> Rows,
    IReadOnlyList<SchemeFacts> Schemes);

/// <summary>
/// Phase 1 (read-only): every employee's V2 leave configuration state, derived on request from current
/// dbo.Payroll_Employee values and the V2 assignment tables. Nothing is written; nothing is cached, so each load and
/// each "Check employee assignments" reflects the data at that moment. It does not detect intermediate changes.
/// </summary>
public sealed class EmployeeLeaveSchemeService(
    IEmployeeLeaveDataReader reader,
    ILeaveProcessingModeReader modeReader,
    ILeaveSetupRepository leaveSetup,
    IConditionOfServiceLookup conditionsOfService,
    TimeProvider timeProvider)
{
    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public async Task<EmployeeLeaveOverview> GetOverviewAsync(CancellationToken cancellationToken)
    {
        var mode = await modeReader.GetAsync(cancellationToken);
        var v2Start = (await leaveSetup.GetAsync(cancellationToken))?.LeaveStartDate;
        var data = await reader.LoadAsync(cancellationToken);
        var conditions = (await conditionsOfService.GetAllAsync(cancellationToken)).ToDictionary(item => item.Id, item => item.Name);

        var today = Today;
        var schemes = data.Schemes.ToDictionary(s => s.Id);
        var context = new EvaluationContext(today, v2Start, schemes, data.LeaveTypes.ToDictionary(t => t.Id), conditions);
        var assignments = data.Assignments.ToLookup(a => a.EmployeeId);
        var extras = data.Extras.ToLookup(x => x.EmployeeId);

        var rows = data.Employees
            .Select(employee =>
            {
                var evaluation = EmployeeLeaveEvaluator.Evaluate(employee.Facts, assignments[employee.Id], extras[employee.Id], context);
                var scheme = evaluation.CurrentAssignment?.LeaveSchemeId is int id ? schemes.GetValueOrDefault(id)?.Description : null;
                return new EmployeeLeaveRow(employee, evaluation, scheme);
            })
            .ToList();

        return new EmployeeLeaveOverview(mode, v2Start, today, rows, data.Schemes);
    }
}

/// <summary>Counts per state for "Check employee assignments" (computed from the same evaluation, nothing stored).</summary>
public sealed record EmployeeLeaveSummary(
    int Employees,
    int NotConfigured,
    int NotEntitled,
    int Assigned,
    int RequiresReview,
    int Paused,
    int EndedBeforeV2Start,
    int EmploymentDataErrors)
{
    public static EmployeeLeaveSummary From(IReadOnlyList<EmployeeLeaveRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return new(
            rows.Count,
            rows.Count(r => r.Evaluation.State == EmployeeLeaveState.NotConfigured && r.Evaluation.EvaluationDate is not null),
            rows.Count(r => r.Evaluation.State == EmployeeLeaveState.NotEntitled),
            rows.Count(r => r.Evaluation.State == EmployeeLeaveState.Assigned),
            rows.Count(r => r.Evaluation.State == EmployeeLeaveState.RequiresReview),
            rows.Count(r => r.Evaluation.Paused),
            rows.Count(r => r.Evaluation.EvaluationDate is null && r.Evaluation.EmploymentStatus != EmploymentStatus.DataError),
            rows.Count(r => r.Evaluation.EmploymentStatus == EmploymentStatus.DataError));
    }
}
