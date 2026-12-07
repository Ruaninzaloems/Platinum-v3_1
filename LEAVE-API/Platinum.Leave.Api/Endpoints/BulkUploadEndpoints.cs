using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Api.Export;
using Platinum.Leave.Api.Import;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.BulkUploads;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// Leave Management › Bulk Upload: per transaction type, download the Excel template, check an uploaded file (nothing
/// is saved) and import its valid rows as drafts. Permissions follow the capture pages: leave requests need Capture
/// Leave; adjustments and encashments need Leave Adjustments; opening balances also need Capture Opening Balances.
/// The uploads are multipart forms; the global middleware still requires the X-XSRF-TOKEN header on them.
/// </summary>
internal static class BulkUploadEndpoints
{
    public const long MaxFileBytes = 5 * 1024 * 1024;

    public static IEndpointRouteBuilder MapBulkUploadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/bulk-upload").WithTags("Bulk Upload").RequireAuthorization();

        group.MapGet("/types", async (ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken) =>
            {
                var granted = await permissions.GetAsync(user.UserId, cancellationToken);
                return TypedResults.Ok(Enum.GetValues<TransactionUploadType>().Where(type => Allowed(type, granted)).ToList());
            })
            .WithName("GetBulkUploadTypes");

        group.MapGet("/{type}/template", async Task<IResult> (
                TransactionUploadType type, TransactionUploadService service, ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken) =>
            {
                if (await RefusedAsync(type, user, permissions, cancellationToken) is { } refused)
                {
                    return refused;
                }

                var template = await service.GetTemplateAsync(type, cancellationToken);
                var fileName = $"leave-{Slug(type)}-upload-{service.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx";
                return TypedResults.File(XlsxWriter.Write(TemplateSheets(template)), XlsxWriter.ContentType, fileName);
            })
            .WithName("GetBulkUploadTemplate");

        group.MapPost("/{type}/preview", async Task<IResult> (
                TransactionUploadType type, IFormFile? file, TransactionUploadService service, ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken) =>
            {
                if (await RefusedAsync(type, user, permissions, cancellationToken) is { } refused)
                {
                    return refused;
                }

                if (ReadRows(type, file, out var rows) is { } problem)
                {
                    return problem;
                }

                return TypedResults.Ok(await service.PreviewAsync(type, rows, cancellationToken));
            })
            .DisableAntiforgery()
            .WithName("PreviewBulkUpload");

        // The checked file's rows with errors or warnings, as Excel, so they can be worked through offline.
        group.MapPost("/{type}/problems", async Task<IResult> (
                TransactionUploadType type, IFormFile? file, TransactionUploadService service, ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken) =>
            {
                if (await RefusedAsync(type, user, permissions, cancellationToken) is { } refused)
                {
                    return refused;
                }

                if (ReadRows(type, file, out var rows) is { } problem)
                {
                    return problem;
                }

                var preview = await service.PreviewAsync(type, rows, cancellationToken);
                var fileName = $"leave-{Slug(type)}-upload-errors-{service.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx";
                return TypedResults.File(XlsxWriter.Write([("Errors", ProblemSheet(type, file!.FileName, preview))]), XlsxWriter.ContentType, fileName);
            })
            .DisableAntiforgery()
            .WithName("GetBulkUploadProblems");

        // The whole file becomes ONE bulk upload batch, submitted for approval at once (all or nothing).
        group.MapPost("/{type}", async Task<IResult> (
                TransactionUploadType type,
                IFormFile? file,
                [FromForm] string? token,
                [FromForm] string? comment,
                TransactionUploadService service,
                ICurrentUser user,
                CachedUserPermissions permissions,
                CancellationToken cancellationToken) =>
            {
                if (await RefusedAsync(type, user, permissions, cancellationToken) is { } refused)
                {
                    return refused;
                }

                if (ReadRows(type, file, out var rows) is { } problem)
                {
                    return problem;
                }

                var result = await service.ImportAsync(type, rows, token, file!.FileName, comment, cancellationToken);
                var preview = result.Value is { } value ? new Dictionary<string, object?> { ["preview"] = value.Preview } : null;
                return result.Status switch
                {
                    OperationStatus.Succeeded => TypedResults.Ok(result.Value),
                    OperationStatus.Conflict => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message, extensions: preview),
                    _ => TypedResults.Problem(
                        statusCode: StatusCodes.Status400BadRequest,
                        title: result.Message ?? (result.Errors.Count > 0 ? result.Errors[0].Message : "The import failed."),
                        extensions: preview),
                };
            })
            .DisableAntiforgery()
            .WithName("ImportBulkUpload");

        return endpoints;
    }

    /// <summary>Leave requests: Capture Leave. Adjustments and encashments: Leave Adjustments. Opening balances: both adjustment permissions.</summary>
    internal static bool Allowed(TransactionUploadType type, IReadOnlySet<int> granted) => type switch
    {
        TransactionUploadType.LeaveRequest => granted.Contains(LeavePermissions.CaptureLeave),
        TransactionUploadType.OpeningBalance => granted.Contains(LeavePermissions.LeaveAdjustments) && granted.Contains(LeavePermissions.OpeningBalances),
        TransactionUploadType.Adjustment or TransactionUploadType.Encashment => granted.Contains(LeavePermissions.LeaveAdjustments),
        _ => false,
    };

    /// <summary>The data rows under the header row (found by its "Employee ID" and the type's key column).</summary>
    internal static IReadOnlyList<TransactionUploadRow> ParseRows(TransactionUploadType type, IReadOnlyList<string?[]> sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var key = TransactionUploadColumns.KeyColumn(type);
        for (var header = 0; header < sheet.Count; header++)
        {
            var cells = sheet[header];
            if (Find(cells, TransactionUploadColumns.EmployeeId) < 0 || Find(cells, key) < 0)
            {
                continue;
            }

            var columns = TransactionUploadColumns.For(type)
                .Select(name => (Name: name, Index: Find(cells, name)))
                .Where(column => column.Index >= 0)
                .ToList();
            return [.. sheet
                .Select((row, index) => (row, index))
                .Skip(header + 1)
                .Where(r => r.row.Any(cell => !string.IsNullOrWhiteSpace(cell)))
                .Select(r => new TransactionUploadRow(
                    r.index + 1,
                    columns.ToDictionary(c => c.Name, c => c.Index < r.row.Length ? r.row[c.Index] : null, StringComparer.OrdinalIgnoreCase)))];
        }

        // A template of another tab (the header row can be on any row): say which tab it belongs on.
        var otherKey = type == TransactionUploadType.LeaveRequest ? TransactionUploadColumns.LeaveTypeRuleId : TransactionUploadColumns.LeaveTypeId;
        if (sheet.Any(cells => Find(cells, TransactionUploadColumns.EmployeeId) >= 0 && Find(cells, otherKey) >= 0))
        {
            throw new XlsxFormatException(type == TransactionUploadType.LeaveRequest
                ? $"This file has a '{otherKey}' column, so it is an Opening Balance, Adjustment or Encashment file. Upload it on that tab, not on Leave Requests."
                : $"This file has a '{otherKey}' column, so it is a Leave Request file. Upload it on the Leave Requests tab, or use the downloaded {Label(type)} template.");
        }

        throw new XlsxFormatException(
            $"No header row with '{TransactionUploadColumns.EmployeeId}' and '{key}' was found on the first sheet. Use the downloaded {Label(type)} template.");
    }

    private static async Task<IResult?> RefusedAsync(TransactionUploadType type, ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(type))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Unknown upload type.");
        }

        return Allowed(type, await permissions.GetAsync(user.UserId, cancellationToken))
            ? null
            : TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: $"You do not have permission to upload {Label(type).ToLowerInvariant()}s.");
    }

    private static int Find(string?[] cells, string header) =>
        Array.FindIndex(cells, cell => string.Equals(cell?.Trim(), header, StringComparison.OrdinalIgnoreCase));

    private static ProblemHttpResult? ReadRows(TransactionUploadType type, IFormFile? file, out IReadOnlyList<TransactionUploadRow> rows)
    {
        rows = [];
        if (file is null || file.Length == 0)
        {
            return BadRequest("Choose the completed template (.xlsx) to upload.");
        }

        if (file.Length > MaxFileBytes)
        {
            return BadRequest("The file is larger than 5 MB.");
        }

        if (!file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest("Upload an Excel workbook (.xlsx).");
        }

        try
        {
            using var stream = file.OpenReadStream();
            rows = ParseRows(type, XlsxReader.ReadFirstSheet(stream));
        }
        catch (XlsxFormatException exception)
        {
            return BadRequest(exception.Message);
        }

        if (rows.Count == 0)
        {
            return BadRequest("The file has no rows under the header. Fill in the template, then upload it again.");
        }

        return rows.Count > TransactionUploadService.MaxRows
            ? BadRequest($"The file has {rows.Count.ToString(CultureInfo.InvariantCulture)} rows; upload at most {TransactionUploadService.MaxRows.ToString(CultureInfo.InvariantCulture)} at a time.")
            : null;
    }

    private static string Label(TransactionUploadType type) => type switch
    {
        TransactionUploadType.LeaveRequest => "Leave Request",
        TransactionUploadType.OpeningBalance => "Opening Balance",
        TransactionUploadType.Encashment => "Leave Encashment",
        _ => "Leave Adjustment",
    };

    private static string Slug(TransactionUploadType type) => type switch
    {
        TransactionUploadType.LeaveRequest => "requests",
        TransactionUploadType.OpeningBalance => "opening-balances",
        TransactionUploadType.Encashment => "encashments",
        _ => "adjustments",
    };

    private static List<(string Name, TableExport Table)> TemplateSheets(UploadTemplate template)
    {
        static string Date(DateOnly? date) => date is DateOnly d ? d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty;
        static string Number(decimal? value) => value is decimal d ? d.ToString("0.####", CultureInfo.InvariantCulture) : string.Empty;
        static string Unit(BalanceUnit unit) => unit == BalanceUnit.Hours ? "Hours" : "Days";
        static string YesNo(bool value) => value ? "Yes" : "No";

        var type = template.Type;
        var columns = TransactionUploadColumns.For(type);
        List<string> notes = type switch
        {
            TransactionUploadType.LeaveRequest =>
            [
                "One row per leave request. Employee ID from the Employees sheet, Leave Type ID from the Leave Types sheet, Reason for Leave ID from the Reasons for Leave sheet.",
                "Dates as dd/mm/yyyy. End Date blank means a one-day request. Half Day columns: Y or N (blank means N).",
                "The leave days and deduction priorities are calculated as on the capture page. Rows are saved as drafts (source: bulk upload) to submit later.",
            ],
            TransactionUploadType.OpeningBalance =>
            [
                "One row per employee and Leave Type Rule (deduction priority), from the Leave Type Rules sheet. Units in the rule's balance unit (days or hours).",
                $"Effective Date blank means the Leave Start Date{(template.LeaveStartDate is DateOnly start ? $" ({Date(start)})" : string.Empty)}; an opening balance is always dated there.",
                "A Reason is required. Rows are saved as drafts; tick \"Submit the imported drafts for approval\" on the upload page to submit them in the same import.",
            ],
            TransactionUploadType.Encashment =>
            [
                "One row per encashment. Leave Type Rule ID from the Leave Type Rules sheet (encashment must be allowed for the Leave Type).",
                "Units: the days to encash, as a positive number; they are deducted from the balance. Effective Date as dd/mm/yyyy. A Reason is required.",
                "Rows are saved as drafts (source: bulk upload).",
            ],
            _ =>
            [
                "One row per adjustment. Leave Type Rule ID from the Leave Type Rules sheet.",
                "Units: positive adds to the balance, negative deducts (e.g. 2.5 or -1). Effective Date as dd/mm/yyyy. A Reason is required.",
                "Rows are saved as drafts (source: bulk upload).",
            ],
        };
        notes.Add("Do not change the header row. Blank rows are ignored.");

        var sheets = new List<(string Name, TableExport Table)>
        {
            ("Upload", new TableExport($"{Label(type)} Upload", notes, columns, [.. columns.Select(c => c.Length > 14 ? 3.0 : 2.5)], [])),
            ("Employees", new TableExport(
                "Employees",
                ["Employees currently employed. Use the Employee ID."],
                [TransactionUploadColumns.EmployeeId, "Employee Number", "Employee", "Joining Date"],
                [2, 2.5, 5, 2.5],
                [.. template.Employees.OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase).Select(e => (IReadOnlyList<string>)
                [
                    e.Id.ToString(CultureInfo.InvariantCulture), e.EmpCode ?? string.Empty, e.FullName, Date(e.JoiningDate),
                ])])),
        };

        if (type == TransactionUploadType.LeaveRequest)
        {
            sheets.Add(("Leave Types", new TableExport(
                "Leave Types",
                ["Use the Leave Type ID."],
                [TransactionUploadColumns.LeaveTypeId, "Leave Type", "Base Type", "Unit", "Includes Public Holidays", "Document Required"],
                [2, 5, 3, 2, 3, 3],
                [.. template.LeaveTypes.Select(t => (IReadOnlyList<string>)
                [
                    t.Id.ToString(CultureInfo.InvariantCulture), t.Description, t.BaseType == LeaveBaseType.CalendarDays ? "Calendar Days" : "Working Days",
                    Unit(t.Unit), YesNo(t.IncludePublicHolidays), YesNo(t.DocumentRequired),
                ])])));
            sheets.Add(("Reasons for Leave", new TableExport(
                "Reasons for Leave",
                ["Use the Reason for Leave ID of the request's Leave Type. A reason is required before a request can be submitted."],
                [TransactionUploadColumns.LeaveReasonId, TransactionUploadColumns.LeaveTypeId, "Leave Type", "Reason for Leave"],
                [2.5, 2, 4, 5],
                [.. template.Reasons.Select(r => (IReadOnlyList<string>)
                [
                    r.Id.ToString(CultureInfo.InvariantCulture), r.LeaveTypeId.ToString(CultureInfo.InvariantCulture), r.LeaveType, r.Description,
                ])])));
        }
        else
        {
            var rules = type == TransactionUploadType.Encashment ? template.Rules.Where(r => r.AllowEncashment) : template.Rules;
            sheets.Add(("Leave Type Rules", new TableExport(
                "Leave Type Rules",
                ["Use the Leave Type Rule ID (one deduction priority of a Leave Type)."],
                [TransactionUploadColumns.LeaveTypeRuleId, TransactionUploadColumns.LeaveTypeId, "Leave Type", "Deduction Priority", "Rule", "Unit",
                    "Negative Allowed", "Negative Limit", "Encashment Allowed", "Min Encashment", "Max Encashment"],
                [2.5, 2, 4, 2, 5, 1.5, 2, 2, 2, 2, 2],
                [.. rules.Select(r => (IReadOnlyList<string>)
                [
                    r.RuleId.ToString(CultureInfo.InvariantCulture), r.LeaveTypeId.ToString(CultureInfo.InvariantCulture), r.LeaveType,
                    r.DeductionPriority.ToString(CultureInfo.InvariantCulture), r.Rule, Unit(r.Unit),
                    YesNo(r.AllowNegative), r.AllowNegative ? (r.NegativeLimit is null ? "Unlimited" : Number(r.NegativeLimit)) : string.Empty,
                    YesNo(r.AllowEncashment), Number(r.MinEncashment), Number(r.MaxEncashment),
                ])])));
        }

        return sheets;
    }

    /// <summary>One line per row with errors or warnings: its file row number, employee, transaction and every message.</summary>
    internal static TableExport ProblemSheet(TransactionUploadType type, string fileName, UploadPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var problems = preview.Rows.Where(r => r.Status != UploadRowStatus.Ready || r.Warnings.Count > 0).ToList();
        return new TableExport(
            $"{Label(type)} Upload: Errors and Warnings",
            [
                $"File: {fileName}",
                $"{preview.Ready.ToString(CultureInfo.InvariantCulture)} ready, {preview.Errors.ToString(CultureInfo.InvariantCulture)} with errors. Row is the row number in the uploaded file.",
            ],
            ["Row", "Employee ID", "Employee", "Transaction", "Status", "Errors", "Warnings"],
            [1, 1.5, 4, 6, 2, 8, 6],
            [.. problems.Select(r => (IReadOnlyList<string>)
            [
                r.RowNumber.ToString(CultureInfo.InvariantCulture),
                r.EmployeeId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                r.EmployeeName ?? string.Empty,
                r.Description ?? string.Empty,
                r.Status == UploadRowStatus.Ready ? "Ready, with warnings" : "Error",
                string.Join("; ", r.Errors),
                string.Join("; ", r.Warnings),
            ])],
            new HashSet<int> { 0, 1 });
    }

    private static ProblemHttpResult BadRequest(string message) => TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: message);
}
