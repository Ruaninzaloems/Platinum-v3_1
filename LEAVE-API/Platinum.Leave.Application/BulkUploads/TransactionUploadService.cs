using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveReasons;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Application.LeaveAdjustments;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.BulkUploads;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.BulkUploads;

/// <summary>What one upload file holds; each type has its own template.</summary>
public enum TransactionUploadType
{
    LeaveRequest = 1,
    OpeningBalance = 2,
    Adjustment = 3,
    Encashment = 4,
}

/// <summary>The column headers of the upload templates (matched case-insensitively).</summary>
public static class TransactionUploadColumns
{
    public const string EmployeeId = "Employee ID";
    public const string LeaveTypeId = "Leave Type ID";
    public const string StartDate = "Start Date";
    public const string EndDate = "End Date";
    public const string FirstDayHalf = "First Day Half Day";
    public const string LastDayHalf = "Last Day Half Day";
    public const string LeaveReasonId = "Reason for Leave ID";
    public const string ManualDocumentNumber = "Manual Document Number";
    public const string Notes = "Notes";
    public const string LeaveTypeRuleId = "Leave Type Rule ID";
    public const string Units = "Units";
    public const string EffectiveDate = "Effective Date";
    public const string Reason = "Reason";

    /// <summary>The columns of a type's template, in order.</summary>
    public static IReadOnlyList<string> For(TransactionUploadType type) => type == TransactionUploadType.LeaveRequest
        ? [EmployeeId, LeaveTypeId, StartDate, EndDate, FirstDayHalf, LastDayHalf, LeaveReasonId, ManualDocumentNumber, Notes]
        : [EmployeeId, LeaveTypeRuleId, Units, EffectiveDate, Reason, ManualDocumentNumber];

    /// <summary>The second column that identifies a type's header row (with Employee ID).</summary>
    public static string KeyColumn(TransactionUploadType type) => type == TransactionUploadType.LeaveRequest ? LeaveTypeId : LeaveTypeRuleId;
}

/// <summary>One data row of an uploaded sheet: its spreadsheet row number and its cells by column header.</summary>
public sealed record TransactionUploadRow(int RowNumber, IReadOnlyDictionary<string, string?> Cells)
{
    public string? this[string column] => Cells.TryGetValue(column, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}

public enum UploadRowStatus
{
    /// <summary>Valid: will be (or was) saved.</summary>
    Ready,

    /// <summary>Invalid: will not be saved.</summary>
    Error,
}

/// <param name="Description">What the row would create, e.g. "Annual Leave · 05/04/2027 – 06/04/2027 · 2 days".</param>
/// <param name="Warnings">Points that do not stop a draft from being saved (they must be resolved before submission).</param>
/// <param name="DocumentNumber">After an import: the document created (LR-/LA-).</param>
public sealed record UploadRowResult(
    int RowNumber,
    int? EmployeeId,
    string? EmployeeName,
    string? Description,
    UploadRowStatus Status,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    string? DocumentNumber = null);

/// <param name="Token">Fingerprint of the Ready rows; the import is refused when the rows it can save differ.</param>
public sealed record UploadPreview(TransactionUploadType Type, string Token, IReadOnlyList<UploadRowResult> Rows)
{
    public int Ready => Rows.Count(r => r.Status == UploadRowStatus.Ready);

    public int Errors => Rows.Count(r => r.Status == UploadRowStatus.Error);
}

/// <param name="Imported">The transactions in the batch.</param>
/// <param name="UploadBatchId">The batch created (BU-{id}), submitted for approval as a whole.</param>
/// <param name="ApprovedAutomatically">
/// The uploader was the only eligible approver at every level, so the batch was approved and posted at once.
/// </param>
public sealed record UploadResult(int Imported, UploadPreview Preview, int? UploadBatchId = null, bool ApprovedAutomatically = false);

public sealed record UploadTemplateEmployee(int Id, string? EmpCode, string FullName, DateOnly? JoiningDate);

public sealed record UploadTemplateRule(
    int RuleId,
    int LeaveTypeId,
    string LeaveType,
    int DeductionPriority,
    string Rule,
    BalanceUnit Unit,
    bool AllowNegative,
    decimal? NegativeLimit,
    bool AllowEncashment,
    decimal? MinEncashment,
    decimal? MaxEncashment);

public sealed record UploadTemplateLeaveType(int Id, string Description, LeaveBaseType BaseType, BalanceUnit Unit, bool IncludePublicHolidays, bool DocumentRequired);

public sealed record UploadTemplateReason(int Id, int LeaveTypeId, string LeaveType, string Description);

public sealed record UploadTemplate(
    TransactionUploadType Type,
    DateOnly? LeaveStartDate,
    IReadOnlyList<UploadTemplateEmployee> Employees,
    IReadOnlyList<UploadTemplateLeaveType> LeaveTypes,
    IReadOnlyList<UploadTemplateRule> Rules,
    IReadOnlyList<UploadTemplateReason> Reasons);

/// <summary>
/// Leave Management › Bulk Upload: leave requests, opening balances, adjustments and encashments from an Excel
/// template, one transaction type per file (docs/bulk-upload-batch-approval-design.md). Every row goes through the same
/// checks as the capture pages and a submission (errors and warnings both block), plus clashes between rows of the
/// file (overlapping leave of one employee, two opening balances for one employee and rule). The import is all or
/// nothing, in ONE database transaction holding the balance lock of every employee in the file: every row is saved and
/// submitted into a new bulk upload batch (with its reservation), and the batch's approval run is started. When any row
/// fails, or the rows differ from those the user checked, nothing is saved and the results are returned.
/// </summary>
public sealed class TransactionUploadService(
    LeaveCaptureService capture,
    LeaveAdjustmentService adjustments,
    IEmployeeLeaveDataReader employees,
    ILeaveTypeRepository leaveTypes,
    ILeaveReasonRepository reasons,
    ILeaveSetupRepository setup,
    LeaveSubmissionService submission,
    ApprovalRouting.ApprovalEngine engine,
    IUploadBatchRepository batches,
    Abstractions.ICurrentUser currentUser,
    TimeProvider timeProvider,
    Abstractions.IOperationProgress? operationProgress = null)
{
    public const int MaxRows = 1000;

    private readonly Abstractions.IOperationProgress progress = operationProgress ?? Abstractions.NoOperationProgress.Instance;

    public const string ChangedMessage =
        "The data changed after the file was checked, so nothing was imported. Review the new check results, then import again.";

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public async Task<UploadTemplate> GetTemplateAsync(TransactionUploadType type, CancellationToken cancellationToken)
    {
        var data = await employees.LoadAsync(cancellationToken);
        var types = await LoadTypesAsync(cancellationToken);
        var reasonRows = type == TransactionUploadType.LeaveRequest
            ? [.. (await reasons.GetAllAsync(cancellationToken))
                .Where(r => r.Enabled && types.ContainsKey(r.LeaveTypeId))
                .OrderBy(r => types[r.LeaveTypeId].Description, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Description, StringComparer.OrdinalIgnoreCase)
                .Select(r => new UploadTemplateReason(r.Id, r.LeaveTypeId, types[r.LeaveTypeId].Description, r.Description))]
            : new List<UploadTemplateReason>();
        var ordered = types.Values.OrderBy(t => t.Description, StringComparer.OrdinalIgnoreCase).ToList();
        return new UploadTemplate(
            type,
            (await setup.GetAsync(cancellationToken))?.LeaveStartDate,
            [.. data.Employees
                .Where(e => e.EndDate is null || e.EndDate >= Today)
                .Select(e => new UploadTemplateEmployee(e.Id, e.EmpCode, e.FullName, e.JoiningDate))],
            [.. ordered.Select(t => new UploadTemplateLeaveType(t.Id, t.Description, t.LeaveBaseType, t.BalanceUnit, t.IncludePublicHolidays, t.DocumentRequired))],
            [.. ordered.SelectMany(t => t.Rules.OrderBy(r => r.DeductionPriority).Select(r => new UploadTemplateRule(
                r.Id, t.Id, t.Description, r.DeductionPriority, r.Description, t.BalanceUnit,
                t.AllowNegativeBalance, t.NegativeBalanceLimit, t.AllowEncashment, t.MinEncashment, t.MaxEncashment)))],
            reasonRows);
    }

    /// <summary>Checks every row without saving anything.</summary>
    public async Task<UploadPreview> PreviewAsync(TransactionUploadType type, IReadOnlyList<TransactionUploadRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var context = await ContextAsync(cancellationToken);
        var results = new List<UploadRowResult>();
        var accepted = new List<Parsed>();
        foreach (var row in rows)
        {
            progress.Report("Checking the rows", results.Count, rows.Count);
            var parsed = Parse(type, row, context);
            if (parsed.Errors.Count == 0)
            {
                parsed.Errors.AddRange(ClashesWith(accepted, parsed));
            }

            if (parsed.Errors.Count == 0)
            {
                await EvaluateAsync(parsed, cancellationToken);

                // Every row is submitted with the file, and a submission refuses warnings too (missing document,
                // negative balance, ...): here they block the row as well.
                parsed.Errors.AddRange(parsed.Warnings);
                parsed.Warnings.Clear();
            }

            if (parsed.Errors.Count == 0)
            {
                accepted.Add(parsed);
            }

            results.Add(parsed.Result());
        }

        return new UploadPreview(type, Token(accepted), results);
    }

    /// <summary>
    /// Imports the file as ONE bulk upload batch, all or nothing, in one database transaction: every row is saved, then
    /// submitted into the batch (with every check of a single submission and its reservation), and the batch's approval
    /// run is started. Refused with the results when any row fails, when the rows that can be saved no longer match
    /// <paramref name="token"/>, when a save conflicts with a concurrent change, or when no active default Bulk Upload
    /// approval workflow exists. <paramref name="compareToken"/> false is for a caller that checked the rows itself and
    /// compares its own token (the legacy opening-balance conversion): every row is still validated here.
    /// </summary>
    public async Task<OperationResult<UploadResult>> ImportAsync(
        TransactionUploadType type,
        IReadOnlyList<TransactionUploadRow> rows,
        string? token,
        string? fileName,
        string? comment,
        CancellationToken cancellationToken,
        bool compareToken = true)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var context = await ContextAsync(cancellationToken);

        // Every employee of the file is locked before anything is read for the import (ascending, no deadlocks).
        var employeeIds = rows.Select(row => Parse(type, row, context).EmployeeId).OfType<int>().Distinct().ToList();
        return await engine.RunSubmissionAsync(employeeIds, async () =>
        {
            var results = new List<Parsed>();
            var saved = new List<Parsed>();
            foreach (var row in rows)
            {
                progress.Report("Saving the rows", results.Count, rows.Count);
                var parsed = Parse(type, row, context);
                if (parsed.Errors.Count == 0)
                {
                    // Rows saved earlier in this import are visible to the checks of the later ones (overlaps,
                    // a second opening balance), so the services' own validation covers clashes within the file.
                    var outcome = await SaveAsync(parsed, cancellationToken);
                    if (outcome is { Status: not OperationStatus.Succeeded and not OperationStatus.Invalid })
                    {
                        return new OperationResult<UploadResult>(
                            OperationStatus.Conflict, null, [], $"Row {Number(row.RowNumber)}: {outcome.Message ?? ChangedMessage} Nothing was imported.");
                    }

                    if (outcome.Status == OperationStatus.Succeeded)
                    {
                        saved.Add(parsed);
                    }
                }

                results.Add(parsed);
            }

            if (results.Any(r => r.Errors.Count > 0))
            {
                return Refused(type, results, RowErrorsMessage);
            }

            var preview = new UploadPreview(type, Token(saved), [.. results.Select(r => r.Result())]);
            if (compareToken && !string.Equals(preview.Token, token, StringComparison.Ordinal))
            {
                return new OperationResult<UploadResult>(OperationStatus.Conflict, new UploadResult(0, preview), [], ChangedMessage);
            }

            if (saved.Count == 0)
            {
                return OperationResult.Invalid<UploadResult>(string.Empty, "The file has no rows to import.");
            }

            var batch = UploadBatch.Create((UploadBatchType)(byte)type, fileName ?? "upload.xlsx", saved.Count, comment, currentUser.UserId, UtcNowToTheSecond());
            batches.Add(batch);
            await batches.SaveChangesAsync(cancellationToken);

            var submittedCount = 0;
            // Submit every row into the batch: its checks and reservation, as a single submission would.
            foreach (var parsed in saved)
            {
                progress.Report($"Submitting the rows into batch {batch.DocumentNumber}", submittedCount++, saved.Count);
                var submitted = await submission.SubmitIntoBatchAsync(parsed.Saved!, batch.Id, cancellationToken);
                if (submitted.Status != OperationStatus.Succeeded)
                {
                    parsed.Errors.AddRange(submitted.Errors.Count > 0
                        ? submitted.Errors.Select(e => e.Message)
                        : [submitted.Message ?? "The row could not be submitted."]);
                }
            }

            if (saved.Any(p => p.Errors.Count > 0))
            {
                return Refused(type, results, RowErrorsMessage);
            }

            progress.Report($"Starting the approval of batch {batch.DocumentNumber}");
            var run = await engine.SubmitBatchAsync(batch.Id, cancellationToken);
            if (run.Status != OperationStatus.Succeeded)
            {
                return new OperationResult<UploadResult>(run.Status, null, run.Errors, run.Message);
            }

            foreach (var parsed in saved)
            {
                parsed.DocumentNumber = $"{parsed.DocumentNumber} · {batch.DocumentNumber}";
            }

            return OperationResult.Succeeded(new UploadResult(
                saved.Count,
                new UploadPreview(type, preview.Token, [.. results.Select(r => r.Result())]),
                batch.Id,
                run.Value!.Status == Domain.ApprovalRouting.ApprovalInstanceStatus.Approved));
        }, cancellationToken);
    }

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }

    public const string RowErrorsMessage =
        "Some rows cannot be imported, so nothing was imported: a bulk upload is approved as a whole. Correct the rows marked in red and upload the file again.";

    private static OperationResult<UploadResult> Refused(TransactionUploadType type, IReadOnlyList<Parsed> results, string message)
    {
        // Nothing was kept: the document numbers of the rolled-back drafts are not shown.
        foreach (var parsed in results)
        {
            parsed.DocumentNumber = null;
        }

        var preview = new UploadPreview(type, string.Empty, [.. results.Select(r => r.Result())]);
        return new OperationResult<UploadResult>(OperationStatus.Invalid, new UploadResult(0, preview), [new FieldError(string.Empty, message)], message);
    }

    /// <summary>"Y", "Yes", "True" or "1" (any case) is yes; blank, "N", "No", "False" or "0" is no; null otherwise.</summary>
    public static bool? ParseYesNo(string? text) => text?.Trim().ToUpperInvariant() switch
    {
        null or "" or "N" or "NO" or "FALSE" or "0" => false,
        "Y" or "YES" or "TRUE" or "1" => true,
        _ => null,
    };

    // ---- rows ---------------------------------------------------------------------------------------------------------

    private sealed record UploadContext(
        IReadOnlyDictionary<int, EmployeeRecord> Employees,
        IReadOnlyDictionary<int, LeaveType> LeaveTypes,
        IReadOnlyDictionary<int, (LeaveType Type, LeaveTypeRule Rule)> Rules,
        DateOnly? LeaveStartDate);

    /// <summary>A row as parsed, then checked or saved.</summary>
    private sealed class Parsed(TransactionUploadType type, TransactionUploadRow row)
    {
        public TransactionUploadType Type { get; } = type;

        public TransactionUploadRow Row { get; } = row;

        public int? EmployeeId { get; set; }

        public string? EmployeeName { get; set; }

        public LeaveRequestDetails? Request { get; set; }

        public LeaveAdjustmentDetails? Adjustment { get; set; }

        public string? Description { get; set; }

        public string? DocumentNumber { get; set; }

        public Domain.ApprovalRouting.ApprovalSubjectRef? Saved { get; set; }

        public List<string> Errors { get; } = [];

        public List<string> Warnings { get; } = [];

        /// <summary>The values that identify what the row saves (part of the token).</summary>
        public string Key => Request is { } r
            ? FormattableString.Invariant($"{Row.RowNumber}|{EmployeeId}|{r.LeaveTypeId}|{r.StartDate:yyyyMMdd}|{r.EndDate:yyyyMMdd}|{r.FirstDayIsHalfDay}|{r.LastDayIsHalfDay}|{r.LeaveReasonId}|{r.ManualDocumentNumber}|{r.Notes}")
            : FormattableString.Invariant($"{Row.RowNumber}|{EmployeeId}|{Adjustment!.AdjustmentType}|{Adjustment.LeaveTypeRuleId}|{Adjustment.Units}|{Adjustment.EffectiveDate:yyyyMMdd}|{Adjustment.Reason}|{Adjustment.ManualDocumentNumber}");

        public UploadRowResult Result() => new(
            Row.RowNumber,
            EmployeeId,
            EmployeeName,
            Description,
            Errors.Count == 0 ? UploadRowStatus.Ready : UploadRowStatus.Error,
            [.. Errors],
            [.. Warnings],
            DocumentNumber);
    }

    private async Task<UploadContext> ContextAsync(CancellationToken cancellationToken)
    {
        var data = await employees.LoadAsync(cancellationToken);
        var types = await LoadTypesAsync(cancellationToken);
        return new UploadContext(
            data.Employees.ToDictionary(e => e.Id),
            types,
            types.Values.SelectMany(t => t.Rules.Select(r => (Type: t, Rule: r))).ToDictionary(x => x.Rule.Id),
            (await setup.GetAsync(cancellationToken))?.LeaveStartDate);
    }

    private async Task<Dictionary<int, LeaveType>> LoadTypesAsync(CancellationToken cancellationToken)
    {
        var result = new Dictionary<int, LeaveType>();
        foreach (var summary in await leaveTypes.SearchAsync(null, cancellationToken))
        {
            if (await leaveTypes.GetAsync(summary.Id, cancellationToken) is { } type)
            {
                result[type.Id] = type;
            }
        }

        return result;
    }

    private static Parsed Parse(TransactionUploadType type, TransactionUploadRow row, UploadContext context)
    {
        var parsed = new Parsed(type, row);
        var employeeId = ParseId(row[TransactionUploadColumns.EmployeeId]);
        if (employeeId is not int id)
        {
            parsed.Errors.Add("Employee ID is missing or not a whole number.");
        }
        else if (!context.Employees.TryGetValue(id, out var employee))
        {
            parsed.EmployeeId = id;
            parsed.Errors.Add($"Employee {Number(id)} does not exist.");
        }
        else
        {
            parsed.EmployeeId = id;
            parsed.EmployeeName = employee.FullName;
        }

        if (type == TransactionUploadType.LeaveRequest)
        {
            ParseRequest(parsed, row, context);
        }
        else
        {
            ParseAdjustment(parsed, row, context);
        }

        return parsed;
    }

    private static void ParseRequest(Parsed parsed, TransactionUploadRow row, UploadContext context)
    {
        var typeId = ParseId(row[TransactionUploadColumns.LeaveTypeId]);
        if (typeId is null)
        {
            parsed.Errors.Add("Leave Type ID is missing or not a whole number (see the Leave Types sheet).");
        }
        else if (!context.LeaveTypes.ContainsKey(typeId.Value))
        {
            parsed.Errors.Add($"Leave Type {Number(typeId.Value)} does not exist.");
        }

        var start = Date(parsed, row, TransactionUploadColumns.StartDate, required: true);
        var end = Date(parsed, row, TransactionUploadColumns.EndDate, required: false) ?? start;
        var firstHalf = YesNo(parsed, row, TransactionUploadColumns.FirstDayHalf);
        var lastHalf = YesNo(parsed, row, TransactionUploadColumns.LastDayHalf);
        int? reasonId = null;
        if (row[TransactionUploadColumns.LeaveReasonId] is { } reasonText)
        {
            reasonId = ParseId(reasonText);
            if (reasonId is null)
            {
                parsed.Errors.Add("Reason for Leave ID must be a whole number (see the Reasons for Leave sheet).");
            }
        }

        parsed.Request = new LeaveRequestDetails(
            typeId, start, end, firstHalf, lastHalf, reasonId,
            row[TransactionUploadColumns.ManualDocumentNumber], row[TransactionUploadColumns.Notes]);
        if (parsed.Errors.Count == 0)
        {
            parsed.Errors.AddRange(parsed.Request.Validate().Select(e => e.Message));
        }

        if (typeId is int known && context.LeaveTypes.TryGetValue(known, out var leaveType) && start is DateOnly from)
        {
            parsed.Description = $"{leaveType.Description} · {Period(from, end ?? from)}";
        }
    }

    private static void ParseAdjustment(Parsed parsed, TransactionUploadRow row, UploadContext context)
    {
        var kind = parsed.Type switch
        {
            TransactionUploadType.OpeningBalance => LeaveAdjustmentType.OpeningBalance,
            TransactionUploadType.Encashment => LeaveAdjustmentType.Encashment,
            _ => LeaveAdjustmentType.Adjustment,
        };
        var ruleId = ParseId(row[TransactionUploadColumns.LeaveTypeRuleId]);
        (LeaveType Type, LeaveTypeRule Rule)? rule = null;
        if (ruleId is null)
        {
            parsed.Errors.Add("Leave Type Rule ID is missing or not a whole number (see the Leave Type Rules sheet).");
        }
        else if (context.Rules.TryGetValue(ruleId.Value, out var found))
        {
            rule = found;
        }
        else
        {
            parsed.Errors.Add($"Leave Type Rule {Number(ruleId.Value)} does not exist.");
        }

        decimal? units = null;
        var unitsText = row[TransactionUploadColumns.Units];
        if (unitsText is null || !decimal.TryParse(unitsText, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
        {
            parsed.Errors.Add("Units must be a number (use a full stop for decimals).");
        }
        else if (value == 0m)
        {
            parsed.Errors.Add("Units cannot be zero.");
        }
        else if (kind == LeaveAdjustmentType.Encashment && value < 0m)
        {
            parsed.Errors.Add("Enter the days to encash as a positive number; they are deducted from the balance.");
        }
        else
        {
            units = kind == LeaveAdjustmentType.Encashment ? -value : value;
        }

        var effective = Date(parsed, row, TransactionUploadColumns.EffectiveDate, required: kind != LeaveAdjustmentType.OpeningBalance);
        if (kind == LeaveAdjustmentType.OpeningBalance && effective is null && row[TransactionUploadColumns.EffectiveDate] is null)
        {
            effective = context.LeaveStartDate;
            if (effective is null)
            {
                parsed.Errors.Add("Effective Date is blank and Leave Setup has no Leave Start Date to default it to.");
            }
        }

        parsed.Adjustment = new LeaveAdjustmentDetails(
            kind, rule?.Type.Id, ruleId, units, effective, row[TransactionUploadColumns.Reason], row[TransactionUploadColumns.ManualDocumentNumber]);
        if (parsed.Errors.Count == 0)
        {
            parsed.Errors.AddRange(parsed.Adjustment.Validate().Select(e => e.Message));
        }

        if (rule is { } known && units is decimal signed && effective is DateOnly on)
        {
            var label = kind switch
            {
                LeaveAdjustmentType.OpeningBalance => "Opening balance",
                LeaveAdjustmentType.Encashment => "Encash",
                _ => "Adjust",
            };
            var amount = kind == LeaveAdjustmentType.Encashment ? -signed : signed;
            parsed.Description = $"{known.Type.Description} – {known.Rule.Description} · {label} {Units(amount, known.Type.BalanceUnit, signedValue: kind == LeaveAdjustmentType.Adjustment)} · {DateText(on)}";
        }
    }

    /// <summary>Clashes with rows accepted earlier in the same file.</summary>
    private static IEnumerable<string> ClashesWith(List<Parsed> accepted, Parsed parsed)
    {
        if (parsed.Request is { StartDate: DateOnly start } request)
        {
            var end = request.EndDate ?? start;
            foreach (var other in accepted.Where(o => o.EmployeeId == parsed.EmployeeId && o.Request is not null))
            {
                var otherStart = other.Request!.StartDate!.Value;
                var otherEnd = other.Request.EndDate ?? otherStart;
                if (start <= otherEnd && otherStart <= end)
                {
                    yield return $"Overlaps the leave on row {Number(other.Row.RowNumber)} for the same employee. Leave cannot overlap.";
                }
            }
        }

        if (parsed.Adjustment is { AdjustmentType: LeaveAdjustmentType.OpeningBalance } opening)
        {
            foreach (var other in accepted.Where(o => o.EmployeeId == parsed.EmployeeId
                && o.Adjustment is { AdjustmentType: LeaveAdjustmentType.OpeningBalance } a && a.LeaveTypeRuleId == opening.LeaveTypeRuleId))
            {
                yield return $"Row {Number(other.Row.RowNumber)} already has an opening balance for this employee and rule.";
            }
        }
    }

    /// <summary>The services' own checks, as the capture pages run them (nothing is saved).</summary>
    private async Task EvaluateAsync(Parsed parsed, CancellationToken cancellationToken)
    {
        var employeeId = parsed.EmployeeId!.Value;
        if (parsed.Request is { } request)
        {
            var result = await capture.PreviewAsync(employeeId, request, null, cancellationToken);
            if (result.Status != OperationStatus.Succeeded)
            {
                parsed.Errors.Add(result.Message ?? "The row could not be checked.");
                return;
            }

            var evaluation = result.Value!;
            parsed.Errors.AddRange(evaluation.Errors.Select(e => e.Message));
            parsed.Warnings.AddRange(evaluation.Warnings);
            if (evaluation.Calculation is { } calculation && parsed.Description is not null)
            {
                parsed.Description += $" · {Units(calculation.TotalUnits, calculation.Rules.Unit, signedValue: false)}";
            }

            return;
        }

        var checkedAdjustment = await adjustments.PreviewAsync(employeeId, parsed.Adjustment!, null, cancellationToken);
        if (checkedAdjustment.Status != OperationStatus.Succeeded)
        {
            parsed.Errors.Add(checkedAdjustment.Message ?? "The row could not be checked.");
            return;
        }

        parsed.Errors.AddRange(checkedAdjustment.Value!.Errors.Select(e => e.Message));
        parsed.Warnings.AddRange(checkedAdjustment.Value.Warnings.Where(IsRowWarning));
    }

    /// <summary>Saves the row as a draft through its service (which checks it again).</summary>
    private async Task<OperationResult<object>> SaveAsync(Parsed parsed, CancellationToken cancellationToken)
    {
        var employeeId = parsed.EmployeeId!.Value;
        if (parsed.Request is { } request)
        {
            var created = await capture.CreateDraftAsync(LeaveRequestSource.BulkUpload, employeeId, request, cancellationToken);
            if (created.Status == OperationStatus.Succeeded)
            {
                parsed.Saved = new(ApprovalRouting.ApprovalSubjects.TypeOf(created.Value!), created.Value!.Id);
            }

            return Record(parsed, created, r => $"LR-{Number(r.Id)}");
        }

        var adjustment = await adjustments.CreateAsync(employeeId, parsed.Adjustment!, mayCaptureOpeningBalances: true, LeaveAdjustmentSource.BulkUpload, cancellationToken);
        if (adjustment.Status == OperationStatus.Succeeded)
        {
            parsed.Saved = new(ApprovalRouting.ApprovalSubjects.TypeOf(adjustment.Value!), adjustment.Value!.Id);
        }

        return Record(parsed, adjustment, a => a.DocumentNumber);
    }

    private static OperationResult<object> Record<T>(Parsed parsed, OperationResult<T> result, Func<T, string> number)
        where T : class
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                parsed.DocumentNumber = number(result.Value!);
                return OperationResult.Succeeded<object>(result.Value!);
            case OperationStatus.Invalid:
                parsed.Errors.AddRange(result.Errors.Count > 0 ? result.Errors.Select(e => e.Message) : [result.Message ?? "The row is not valid."]);
                return new OperationResult<object>(OperationStatus.Invalid, null, result.Errors, result.Message);
            case OperationStatus.NotFound:
                parsed.Errors.Add(result.Message ?? "Not found.");
                return new OperationResult<object>(OperationStatus.Invalid, null, [], result.Message);
            default:
                return new OperationResult<object>(result.Status, null, result.Errors, result.Message);
        }
    }

    /// <summary>The adjustment page's general reminders are not row problems.</summary>
    private static bool IsRowWarning(string warning) =>
        warning is not LeaveAdjustmentService.OpeningBalanceReminder and not LeaveAdjustmentService.AdjustmentReminder;

    // ---- values -------------------------------------------------------------------------------------------------------

    private static DateOnly? Date(Parsed parsed, TransactionUploadRow row, string column, bool required)
    {
        var text = row[column];
        if (text is null)
        {
            if (required)
            {
                parsed.Errors.Add($"{column} is required (dd/mm/yyyy).");
            }

            return null;
        }

        var date = EmployeeSchemeImportService.ParseDate(text);
        if (date is null)
        {
            parsed.Errors.Add($"{column} must be a date (dd/mm/yyyy).");
        }

        return date;
    }

    private static bool YesNo(Parsed parsed, TransactionUploadRow row, string column)
    {
        var value = ParseYesNo(row[column]);
        if (value is null)
        {
            parsed.Errors.Add($"{column} must be Y or N (blank means N).");
        }

        return value ?? false;
    }

    private static int? ParseId(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0 ? id
        : double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number > 0 && number == Math.Floor(number) && number <= int.MaxValue ? (int)number
        : null;

    private static string Token(IEnumerable<Parsed> rows)
    {
        var text = string.Join('\n', rows.OrderBy(r => r.Row.RowNumber).Select(r => r.Key));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }

    private static string Period(DateOnly start, DateOnly end) => start == end ? DateText(start) : $"{DateText(start)} – {DateText(end)}";

    private static string DateText(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Units(decimal units, BalanceUnit unit, bool signedValue)
    {
        var text = units.ToString(signedValue ? "+0.####;-0.####" : "0.####", CultureInfo.InvariantCulture);
        return $"{text} {(unit == BalanceUnit.Hours ? "hour(s)" : "day(s)")}";
    }
}
