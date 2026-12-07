using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Application.Employees;

/// <summary>One data row of an uploaded import sheet, as text (RowNumber is the spreadsheet row).</summary>
public sealed record SchemeImportRow(int RowNumber, string? EmployeeId, string? LeaveSchemeId, string? StartDate);

public enum ImportRowStatus
{
    /// <summary>Valid: will be imported.</summary>
    Ready,

    /// <summary>Nothing to do (the employee already has exactly this scheme).</summary>
    Skipped,

    /// <summary>Invalid: will not be imported.</summary>
    Error,
}

public sealed record SchemeImportRowResult(
    int RowNumber,
    int? EmployeeId,
    string? EmployeeName,
    int? LeaveSchemeId,
    string? LeaveScheme,
    DateOnly? StartDate,
    ImportRowStatus Status,
    IReadOnlyList<string> Messages);

/// <param name="Token">Fingerprint of the Ready rows; the import is refused when they differ at import time.</param>
/// <param name="IgnoredRows">Data rows with no Leave Scheme ID (left blank on purpose).</param>
public sealed record SchemeImportPreview(string Token, IReadOnlyList<SchemeImportRowResult> Rows, int IgnoredRows)
{
    public int Ready => Rows.Count(r => r.Status == ImportRowStatus.Ready);

    public int Skipped => Rows.Count(r => r.Status == ImportRowStatus.Skipped);

    public int Errors => Rows.Count(r => r.Status == ImportRowStatus.Error);
}

/// <summary>The import outcome: the assignments created and the (re-validated) preview they came from.</summary>
public sealed record SchemeImportResult(int Imported, SchemeImportPreview Preview);

/// <param name="DefaultStartDate">Prefilled start date: the later of the V2 start and the joining date (null when already assigned).</param>
public sealed record SchemeImportTemplateRow(
    int EmployeeId,
    string EmployeeNumber,
    string FullName,
    string? ConditionOfService,
    EmployeeLeaveState State,
    int? CurrentSchemeId,
    string? CurrentScheme,
    DateOnly? DefaultStartDate);

public sealed record SchemeImportTemplate(
    IReadOnlyList<SchemeImportTemplateRow> Employees,
    IReadOnlyList<SchemeFacts> Schemes,
    IReadOnlyDictionary<int, string> ConditionsOfService,
    DateOnly? V2StartDate);

/// <summary>
/// Bulk import of INITIAL scheme assignments from the Excel template: one Leave Scheme ID (and optional start date) per
/// employee who has no assignment yet. Every row is checked with the same rules as the employee page (employment and
/// V2 start dates, scheme validity, exact Condition of Service match, no overlap) plus file checks (unknown or duplicate
/// employees, invalid IDs and dates) and the pre-engine gate. Changing existing assignments is left to the employee
/// page, where reasons and additional Leave Types are handled. The import re-validates inside one transaction holding
/// the shared entitlement lock and writes all Ready rows or nothing.
/// </summary>
public sealed class EmployeeSchemeImportService(
    IEmployeeLeaveDataReader reader,
    IEmployeeAssignmentRepository repository,
    IEmployeeLeaveUsage usage,
    ILeaveSetupRepository leaveSetup,
    IConditionOfServiceLookup conditionsOfService,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string ChangedMessage =
        "The data changed after the file was checked (another change was saved). Review the new check results, then import again.";

    private const string LockMessage =
        "Another leave entitlement change is being saved right now, so the import did not run. Wait a moment, then try again.";

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public async Task<SchemeImportTemplate> GetTemplateAsync(CancellationToken cancellationToken)
    {
        var (data, context) = await LoadAsync(cancellationToken);
        var assignments = data.Assignments.ToLookup(a => a.EmployeeId);
        var extras = data.Extras.ToLookup(x => x.EmployeeId);
        var rows = new List<SchemeImportTemplateRow>();
        foreach (var employee in data.Employees.OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
        {
            var evaluation = EmployeeLeaveEvaluator.Evaluate(employee.Facts, assignments[employee.Id], extras[employee.Id], context);
            if (evaluation.EvaluationDate is null)
            {
                continue; // employment ended before the V2 start: no assignment is needed
            }

            var current = evaluation.CurrentAssignment;
            var hasActive = assignments[employee.Id].Any(a => a.Status == AssignmentStatus.Active);
            rows.Add(new SchemeImportTemplateRow(
                employee.Id,
                employee.Id.ToString("D8", CultureInfo.InvariantCulture),
                employee.FullName,
                employee.ConditionOfService,
                evaluation.State,
                current?.LeaveSchemeId,
                current?.LeaveSchemeId is int id ? context.Schemes.GetValueOrDefault(id)?.Description : null,
                hasActive ? null : DefaultStart(employee.Facts, context.V2StartDate)));
        }

        return new SchemeImportTemplate(
            rows,
            [.. data.Schemes.Where(s => s.EndDate >= context.Today).OrderBy(s => s.Description, StringComparer.OrdinalIgnoreCase)],
            context.ConditionsOfService,
            context.V2StartDate);
    }

    /// <summary>Checks every row without writing anything.</summary>
    public async Task<SchemeImportPreview> PreviewAsync(IReadOnlyList<SchemeImportRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var (data, context) = await LoadAsync(cancellationToken);
        return await CheckAsync(rows, data, context, cancellationToken);
    }

    /// <summary>
    /// Re-checks inside the locked transaction and creates every Ready row, or nothing: refused (Conflict, with the new
    /// preview) when the Ready rows no longer match <paramref name="token"/>.
    /// </summary>
    public async Task<OperationResult<SchemeImportResult>> ImportAsync(
        IReadOnlyList<SchemeImportRow> rows,
        string? token,
        string fileName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        try
        {
            return await repository.ExecuteLockedAsync(async () =>
            {
                var (data, context) = await LoadAsync(cancellationToken);
                var preview = await CheckAsync(rows, data, context, cancellationToken);
                if (!string.Equals(preview.Token, token, StringComparison.Ordinal))
                {
                    return new OperationResult<SchemeImportResult>(OperationStatus.Conflict, new SchemeImportResult(0, preview), [], ChangedMessage);
                }

                if (preview.Ready == 0)
                {
                    return OperationResult.Invalid<SchemeImportResult>(string.Empty, "The file has no valid rows to import.");
                }

                var userId = currentUser.UserId;
                var now = UtcNowToTheSecond();
                // Browsers can send a Windows path (C:\fakepath\file.xlsx); Path.GetFileName only splits on '\' on Windows.
                var reason = $"Imported from {fileName[(fileName.LastIndexOfAny(['\\', '/']) + 1)..]}";
                if (reason.Length > AssignmentDetails.ReasonMaxLength)
                {
                    reason = reason[..AssignmentDetails.ReasonMaxLength];
                }

                foreach (var row in preview.Rows.Where(r => r.Status == ImportRowStatus.Ready))
                {
                    var assignment = EmployeeLeaveAssignment.Create(
                        row.EmployeeId!.Value, Details(row.LeaveSchemeId!.Value, row.StartDate!.Value), userId, now);
                    await repository.InsertAsync(assignment, cancellationToken);
                    await repository.AddHistoryAsync(
                        EmployeeLeaveAssignmentHistory.Capture(assignment, AssignmentChangeType.Created, Today, reason, userId, now),
                        cancellationToken);
                }

                return OperationResult.Succeeded(new SchemeImportResult(preview.Ready, preview));
            }, cancellationToken);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<SchemeImportResult>(LockMessage);
        }
        catch (UniqueConstraintViolationException)
        {
            return OperationResult.Conflict<SchemeImportResult>(ChangedMessage);
        }
    }

    /// <summary>"dd/MM/yyyy", "yyyy-MM-dd" or an Excel date serial number.</summary>
    public static DateOnly? ParseDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string[] formats = ["dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "yyyy/MM/dd", "dd-MM-yyyy"];
        if (DateOnly.TryParseExact(text.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        // Excel stores typed dates as days since 1899-12-30; accept a plausible range only.
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial is >= 20_000 and <= 80_000
            ? DateOnly.FromDateTime(DateTime.FromOADate(Math.Floor(serial)))
            : null;
    }

    private async Task<SchemeImportPreview> CheckAsync(
        IReadOnlyList<SchemeImportRow> rows,
        EmployeeLeaveData data,
        EvaluationContext context,
        CancellationToken cancellationToken)
    {
        var employees = data.Employees.ToDictionary(e => e.Id);
        var assignments = data.Assignments.ToLookup(a => a.EmployeeId);
        var filled = rows.Where(r => !string.IsNullOrWhiteSpace(r.LeaveSchemeId)).ToList();
        var duplicates = filled
            .Select(r => ParseId(r.EmployeeId))
            .OfType<int>()
            .GroupBy(id => id)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet();
        var gate = new Dictionary<int, DirectChangeCheck>();

        var results = new List<SchemeImportRowResult>();
        foreach (var row in filled)
        {
            var messages = new List<string>();
            var employeeId = ParseId(row.EmployeeId);
            var schemeId = ParseId(row.LeaveSchemeId);
            EmployeeRecord? employee = null;
            SchemeFacts? scheme = null;

            if (employeeId is not int empId)
            {
                messages.Add("Employee ID is missing or not a number.");
            }
            else if (!employees.TryGetValue(empId, out employee))
            {
                messages.Add($"Employee {empId.ToString(CultureInfo.InvariantCulture)} does not exist.");
            }
            else if (duplicates.Contains(empId))
            {
                messages.Add("The employee appears more than once in the file with a Leave Scheme ID.");
            }

            if (schemeId is not int sId)
            {
                messages.Add("Leave Scheme ID must be a whole number from the Leave Schemes sheet.");
            }
            else if (!context.Schemes.TryGetValue(sId, out scheme))
            {
                messages.Add($"Leave Scheme {sId.ToString(CultureInfo.InvariantCulture)} does not exist.");
            }

            var start = ParseDate(row.StartDate);
            if (!string.IsNullOrWhiteSpace(row.StartDate) && start is null)
            {
                messages.Add("Start Date must be a date (dd/mm/yyyy).");
            }
            else if (employee is not null)
            {
                start ??= DefaultStart(employee.Facts, context.V2StartDate);
                if (start is null)
                {
                    messages.Add("Start Date is blank and no V2 leave start date is set in Leave Setup to default it from. " +
                        "Set the V2 leave start date, or enter a Start Date.");
                }
            }

            var status = ImportRowStatus.Error;
            if (messages.Count == 0 && employee is not null && scheme is not null && start is DateOnly from)
            {
                (status, var ruleMessages) = await CheckEmployeeAsync(employee, scheme, from, assignments[employee.Id].ToList(), context, gate, cancellationToken);
                messages.AddRange(ruleMessages);
            }

            results.Add(new SchemeImportRowResult(
                row.RowNumber, employeeId, employee?.FullName, schemeId, scheme?.Description, start, status, messages));
        }

        return new SchemeImportPreview(Token(results), results, rows.Count - filled.Count);
    }

    private async Task<(ImportRowStatus Status, IReadOnlyList<string> Messages)> CheckEmployeeAsync(
        EmployeeRecord employee,
        SchemeFacts scheme,
        DateOnly start,
        List<EmployeeLeaveAssignment> assignments,
        EvaluationContext context,
        Dictionary<int, DirectChangeCheck> gate,
        CancellationToken cancellationToken)
    {
        var active = assignments.Where(a => a.Status == AssignmentStatus.Active).ToList();
        if (active.Count > 0)
        {
            return active.Any(a => a.LeaveSchemeId == scheme.Id && a.Covers(start))
                ? (ImportRowStatus.Skipped, [$"Already assigned to {scheme.Description}."])
                : (ImportRowStatus.Error, ["The employee already has an assignment. Change it on the employee's page."]);
        }

        var errors = AssignmentRules.Validate(Details(scheme.Id, start), employee.Facts, active, scheme, context.V2StartDate, context.ConditionsOfService);
        if (errors.Count > 0)
        {
            return (ImportRowStatus.Error, [.. errors.Select(e => e.Message)]);
        }

        if (!gate.TryGetValue(employee.Id, out var check))
        {
            check = await usage.CheckAsync(employee.Id, cancellationToken);
            gate[employee.Id] = check;
        }

        return check.Allowed
            ? (ImportRowStatus.Ready, [])
            : (ImportRowStatus.Error, [check.Message ?? "Direct changes are not allowed for this employee."]);
    }

    private async Task<(EmployeeLeaveData Data, EvaluationContext Context)> LoadAsync(CancellationToken cancellationToken)
    {
        var data = await reader.LoadAsync(cancellationToken);
        var conditions = (await conditionsOfService.GetAllAsync(cancellationToken)).ToDictionary(item => item.Id, item => item.Name);
        var context = new EvaluationContext(
            Today,
            (await leaveSetup.GetAsync(cancellationToken))?.LeaveStartDate,
            data.Schemes.ToDictionary(s => s.Id),
            data.LeaveTypes.ToDictionary(t => t.Id),
            conditions);
        return (data, context);
    }

    private static AssignmentDetails Details(int schemeId, DateOnly start) => new(AssignmentType.Scheme, schemeId, start, null, null);

    private static DateOnly? DefaultStart(EmployeeFacts employee, DateOnly? v2Start)
    {
        var joining = employee.JoiningDate ?? DateOnly.MinValue;
        return v2Start is DateOnly v2 ? (v2 > joining ? v2 : joining) : null;
    }

    private static int? ParseId(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0 ? id
        : double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number > 0 && number == Math.Floor(number) && number <= int.MaxValue ? (int)number
        : null;

    private static string Token(IEnumerable<SchemeImportRowResult> rows)
    {
        var text = string.Join('\n', rows
            .Where(r => r.Status == ImportRowStatus.Ready)
            .OrderBy(r => r.EmployeeId)
            .Select(r => FormattableString.Invariant($"{r.EmployeeId}|{r.LeaveSchemeId}|{r.StartDate:yyyyMMdd}")));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
