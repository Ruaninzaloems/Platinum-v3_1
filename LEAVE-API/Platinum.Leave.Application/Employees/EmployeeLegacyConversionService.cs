using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Application.Configuration.LegacyConversion;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Application.Employees;

/// <summary>
/// One employee in the legacy conversion. <see cref="AssignmentType"/> is Scheme (the V2 scheme converted from the
/// employee's legacy scheme) or Not Entitled; Error rows say why the employee is not converted.
/// </summary>
public sealed record LegacyAssignmentRow(
    int EmployeeId,
    string EmployeeNumber,
    string FullName,
    string? ConditionOfService,
    string? LegacyScheme,
    AssignmentType? AssignmentType,
    int? LeaveSchemeId,
    string? LeaveScheme,
    DateOnly? StartDate,
    DateOnly? EndDate,
    ImportRowStatus Status,
    IReadOnlyList<string> Messages);

/// <param name="Token">Fingerprint of the Ready rows; the conversion is refused when they differ at convert time.</param>
/// <param name="AlreadyAssigned">Employees left alone because they already have a V2 assignment.</param>
/// <param name="Left">Employees left out because their employment ended before today.</param>
public sealed record LegacyAssignmentPreview(
    string Token,
    DateOnly? V2StartDate,
    IReadOnlyList<LegacyAssignmentRow> Rows,
    int AlreadyAssigned,
    int Left)
{
    public int ReadySchemes => Rows.Count(r => r.Status == ImportRowStatus.Ready && r.AssignmentType == Domain.Employees.AssignmentType.Scheme);

    public int ReadyNotEntitled => Rows.Count(r => r.Status == ImportRowStatus.Ready && r.AssignmentType == Domain.Employees.AssignmentType.NotEntitled);

    public int Ready => ReadySchemes + ReadyNotEntitled;

    public int NotConverted => Rows.Count(r => r.Status != ImportRowStatus.Ready);
}

public sealed record LegacyAssignmentResult(int Converted, LegacyAssignmentPreview Preview);

/// <summary>
/// Converts employees' legacy leave schemes (dbo.Payroll_Employee.LeaveSchemeID) into V2 scheme assignments (agreed
/// 2026-11-09). The V2 scheme is the one converted from the legacy scheme, found by its (normalised) description.
/// Employees with no legacy scheme whose Condition of Service has no V2 scheme at all (e.g. Councillors) are recorded as
/// Not Entitled. Only employees still employed today and without a V2 assignment are converted; it can be run again
/// for employees added later. Every assignment is checked with the employee-page rules and the pre-engine gate, and
/// all Ready rows are written in one locked transaction (or none), like the Excel import.
/// </summary>
public sealed class EmployeeLegacyConversionService(
    IEmployeeLeaveDataReader reader,
    ILegacyConversionStore legacy,
    IEmployeeAssignmentRepository repository,
    IEmployeeLeaveUsage usage,
    ILeaveSetupRepository leaveSetup,
    IConditionOfServiceLookup conditionsOfService,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    IOperationProgress? operationProgress = null)
{
    private readonly IOperationProgress progress = operationProgress ?? NoOperationProgress.Instance;

    public const string ChangedMessage =
        "The data changed after the check (another change was saved). Review the new results, then convert again.";

    private const string LockMessage =
        "Another leave entitlement change is being saved right now, so the conversion did not run. Wait a moment, then try again.";

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    /// <summary>What would be converted; nothing is saved.</summary>
    public async Task<LegacyAssignmentPreview> PreviewAsync(CancellationToken cancellationToken) =>
        await CheckAsync(await LoadAsync(cancellationToken), cancellationToken);

    /// <summary>Re-checks inside the locked transaction and creates every Ready row, or nothing (Conflict when changed).</summary>
    public async Task<OperationResult<LegacyAssignmentResult>> ConvertAsync(string? token, CancellationToken cancellationToken)
    {
        try
        {
            return await repository.ExecuteLockedAsync(async () =>
            {
                progress.Report("Checking the employees again");
                var preview = await CheckAsync(await LoadAsync(cancellationToken), cancellationToken);
                if (!string.Equals(preview.Token, token, StringComparison.Ordinal))
                {
                    return new OperationResult<LegacyAssignmentResult>(
                        OperationStatus.Conflict, new LegacyAssignmentResult(0, preview), [], ChangedMessage);
                }

                if (preview.Ready == 0)
                {
                    return OperationResult.Invalid<LegacyAssignmentResult>(string.Empty, "There are no employees to convert.");
                }

                var userId = currentUser.UserId;
                var now = UtcNowToTheSecond();
                var ready = preview.Rows.Where(r => r.Status == ImportRowStatus.Ready).ToList();
                for (var index = 0; index < ready.Count; index++)
                {
                    var row = ready[index];
                    progress.Report("Creating the scheme assignments", index, ready.Count);
                    var details = Details(row);
                    var assignment = EmployeeLeaveAssignment.Create(row.EmployeeId, details, userId, now);
                    await repository.InsertAsync(assignment, cancellationToken);
                    await repository.AddHistoryAsync(
                        EmployeeLeaveAssignmentHistory.Capture(assignment, AssignmentChangeType.Created, Today, HistoryReason(row), userId, now),
                        cancellationToken);
                }

                return OperationResult.Succeeded(new LegacyAssignmentResult(preview.Ready, preview));
            }, cancellationToken);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<LegacyAssignmentResult>(LockMessage);
        }
        catch (UniqueConstraintViolationException)
        {
            return OperationResult.Conflict<LegacyAssignmentResult>(ChangedMessage);
        }
    }

    /// <summary>The Not Entitled reason recorded on the assignment (Not Entitled needs one).</summary>
    public static string NotEntitledReason(string? conditionOfService) =>
        $"Converted from legacy leave: no leave scheme exists for {conditionOfService ?? "this Condition of Service"} in the legacy system or in Platinum Leave.";

    private async Task<LegacyAssignmentPreview> CheckAsync(Loaded loaded, CancellationToken cancellationToken)
    {
        var (data, context, legacySchemes, employeeSchemes) = loaded;
        var assignments = data.Assignments.ToLookup(a => a.EmployeeId);
        var extras = data.Extras.ToLookup(x => x.EmployeeId);
        var v2ByName = data.Schemes
            .GroupBy(s => LegacyConversionPlanner.Normalize(s.Description), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.EndDate).First(), StringComparer.OrdinalIgnoreCase);

        var rows = new List<LegacyAssignmentRow>();
        var alreadyAssigned = 0;
        var left = 0;
        foreach (var employee in data.Employees.OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
        {
            var evaluation = EmployeeLeaveEvaluator.Evaluate(employee.Facts, assignments[employee.Id], extras[employee.Id], context);
            if (evaluation.EvaluationDate is null || employee.EndDate is DateOnly end && end < context.Today)
            {
                left++; // employment ended (before the V2 start or before today): agreed not to convert
                continue;
            }

            var active = assignments[employee.Id].Where(a => a.Status == AssignmentStatus.Active).ToList();
            if (active.Count > 0)
            {
                alreadyAssigned++;
                continue;
            }

            rows.Add(await RowAsync(employee, employeeSchemes.GetValueOrDefault(employee.Id), legacySchemes, v2ByName, data.Schemes, context, cancellationToken));
        }

        return new LegacyAssignmentPreview(Token(rows), context.V2StartDate, rows, alreadyAssigned, left);
    }

    private async Task<LegacyAssignmentRow> RowAsync(
        EmployeeRecord employee,
        int? legacySchemeId,
        Dictionary<int, string> legacySchemes,
        Dictionary<string, SchemeFacts> v2ByName,
        IReadOnlyList<SchemeFacts> schemes,
        EvaluationContext context,
        CancellationToken cancellationToken)
    {
        var number = employee.Id.ToString("D8", CultureInfo.InvariantCulture);
        var conditionName = employee.ConditionOfServiceId is int cos ? context.ConditionsOfService.GetValueOrDefault(cos) : null;
        string? legacyName = legacySchemeId is int legacyId and > 0 ? legacySchemes.GetValueOrDefault(legacyId) : null;

        // Fixed-term employees: the assignment ends with their employment (the employee-page rule).
        DateOnly? until = employee.EndDate is DateOnly ends && ends < AssignmentDetails.OpenEnd ? ends : null;
        LegacyAssignmentRow Row(AssignmentType? type, SchemeFacts? scheme, DateOnly? start, ImportRowStatus status, params string[] messages) =>
            new(employee.Id, number, employee.FullName, conditionName, legacyName, type, scheme?.Id, scheme?.Description, start, until, status, messages);

        var start = DefaultStart(employee.Facts, context.V2StartDate);
        if (start is not DateOnly from)
        {
            return Row(null, null, null, ImportRowStatus.Error, "No Leave Start Date is set in Leave Setup.");
        }

        if (legacySchemeId is int id and > 0)
        {
            if (legacyName is null)
            {
                return Row(null, null, from, ImportRowStatus.Error,
                    $"The legacy scheme ({id.ToString(CultureInfo.InvariantCulture)}) does not exist in EMS. Assign a scheme on the employee's page.");
            }

            if (!v2ByName.TryGetValue(LegacyConversionPlanner.Normalize(legacyName), out var scheme))
            {
                return Row(null, null, from, ImportRowStatus.Error,
                    $"The legacy scheme \"{legacyName}\" has no Leave Scheme in Platinum Leave (it was not converted). Assign a scheme on the employee's page.");
            }

            var details = new AssignmentDetails(AssignmentType.Scheme, scheme.Id, from, until, null);
            var (status, messages) = await CheckRulesAsync(employee, details, scheme, context, cancellationToken);
            return Row(AssignmentType.Scheme, scheme, from, status, [.. messages]);
        }

        if (employee.ConditionOfServiceId is not int conditionId)
        {
            return Row(null, null, from, ImportRowStatus.Error, "No legacy scheme and no Condition of Service in Payroll. Assign it on the employee's page.");
        }

        if (schemes.Any(s => s.ConditionOfServiceId == conditionId && s.StartDate <= from && s.EndDate >= from))
        {
            return Row(null, null, from, ImportRowStatus.Error,
                "No legacy scheme, but Platinum Leave has schemes for this Condition of Service. Assign the right one on the employee's page.");
        }

        var notEntitled = new AssignmentDetails(AssignmentType.NotEntitled, null, from, until, NotEntitledReason(conditionName));
        var (neStatus, neMessages) = await CheckRulesAsync(employee, notEntitled, null, context, cancellationToken);
        return Row(AssignmentType.NotEntitled, null, from, neStatus, [.. neMessages]);
    }

    /// <summary>The employee-page rules and the pre-engine gate.</summary>
    private async Task<(ImportRowStatus Status, IReadOnlyList<string> Messages)> CheckRulesAsync(
        EmployeeRecord employee,
        AssignmentDetails details,
        SchemeFacts? scheme,
        EvaluationContext context,
        CancellationToken cancellationToken)
    {
        var errors = AssignmentRules.Validate(details, employee.Facts, [], scheme, context.V2StartDate, context.ConditionsOfService);
        if (errors.Count > 0)
        {
            return (ImportRowStatus.Error, [.. errors.Select(e => e.Message)]);
        }

        var check = await usage.CheckAsync(employee.Id, cancellationToken);
        return check.Allowed
            ? (ImportRowStatus.Ready, [])
            : (ImportRowStatus.Error, [check.Message ?? "Direct changes are not allowed for this employee."]);
    }

    private async Task<Loaded> LoadAsync(CancellationToken cancellationToken)
    {
        var data = await reader.LoadAsync(cancellationToken);
        var conditions = (await conditionsOfService.GetAllAsync(cancellationToken)).ToDictionary(item => item.Id, item => item.Name);
        var context = new EvaluationContext(
            Today,
            (await leaveSetup.GetAsync(cancellationToken))?.LeaveStartDate,
            data.Schemes.ToDictionary(s => s.Id),
            data.LeaveTypes.ToDictionary(t => t.Id),
            conditions);
        var legacySchemes = (await legacy.ReadLegacyAsync(cancellationToken)).Schemes
            .ToDictionary(s => s.Id, s => LegacyConversionPlanner.Normalize(s.Name));
        var employeeSchemes = await legacy.ReadEmployeeSchemesAsync(cancellationToken);
        return new Loaded(data, context, legacySchemes, employeeSchemes);
    }

    private static AssignmentDetails Details(LegacyAssignmentRow row) => row.AssignmentType == AssignmentType.NotEntitled
        ? new AssignmentDetails(AssignmentType.NotEntitled, null, row.StartDate, row.EndDate, NotEntitledReason(row.ConditionOfService))
        : new AssignmentDetails(AssignmentType.Scheme, row.LeaveSchemeId, row.StartDate, row.EndDate, null);

    private static string HistoryReason(LegacyAssignmentRow row) => row.AssignmentType == AssignmentType.NotEntitled
        ? NotEntitledReason(row.ConditionOfService)
        : $"Converted from legacy leave scheme \"{row.LegacyScheme}\".";

    private static DateOnly? DefaultStart(EmployeeFacts employee, DateOnly? v2Start)
    {
        var joining = employee.JoiningDate ?? DateOnly.MinValue;
        return v2Start is DateOnly v2 ? (v2 > joining ? v2 : joining) : null;
    }

    private static string Token(IEnumerable<LegacyAssignmentRow> rows)
    {
        var text = string.Join('\n', rows
            .Where(r => r.Status == ImportRowStatus.Ready)
            .OrderBy(r => r.EmployeeId)
            .Select(r => FormattableString.Invariant($"{r.EmployeeId}|{r.AssignmentType}|{r.LeaveSchemeId}|{r.StartDate:yyyyMMdd}|{r.EndDate:yyyyMMdd}")));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }

    private sealed record Loaded(
        EmployeeLeaveData Data,
        EvaluationContext Context,
        Dictionary<int, string> LegacySchemes,
        IReadOnlyDictionary<int, int?> EmployeeSchemes);
}
