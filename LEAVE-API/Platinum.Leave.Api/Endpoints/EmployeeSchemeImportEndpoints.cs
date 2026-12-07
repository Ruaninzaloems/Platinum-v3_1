using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Authorization;
using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Platinum.Leave.Api.Export;
using Platinum.Leave.Api.Import;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// Leave Management › Employee Leave Schemes › Import: download the Excel template, check an uploaded file (nothing is
/// saved) and import its valid rows. The uploads are multipart forms; the global middleware still requires the
/// X-XSRF-TOKEN header on them, so the per-endpoint form antiforgery check (which needs UseAntiforgery) is off.
/// </summary>
internal static class EmployeeSchemeImportEndpoints
{
    public const long MaxFileBytes = 5 * 1024 * 1024;

    internal const string EmployeeIdHeader = "Employee ID";
    internal const string LeaveSchemeIdHeader = "Leave Scheme ID";
    internal const string StartDateHeader = "Start Date";

    public static IEndpointRouteBuilder MapEmployeeSchemeImportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/employee-schemes/import").WithTags("Employee Leave Schemes").RequireAuthorization(LeavePolicies.For(LeavePermissions.EmployeeSchemes));

        group.MapGet("/template", async (EmployeeSchemeImportService service, CancellationToken cancellationToken) =>
            {
                var template = await service.GetTemplateAsync(cancellationToken);
                var fileName = $"employee-leave-schemes-import-{service.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx";
                return TypedResults.File(XlsxWriter.Write(TemplateSheets(template)), XlsxWriter.ContentType, fileName);
            })
            .WithName("GetEmployeeSchemeImportTemplate");

        group.MapPost("/preview", async Task<IResult> (IFormFile? file, EmployeeSchemeImportService service, CancellationToken cancellationToken) =>
            {
                if (ReadRows(file, out var rows) is { } problem)
                {
                    return problem;
                }

                return TypedResults.Ok(PreviewResponse.From(await service.PreviewAsync(rows, cancellationToken)));
            })
            .DisableAntiforgery()
            .WithName("PreviewEmployeeSchemeImport");

        group.MapPost("", async Task<IResult> (IFormFile? file, [FromForm] string? token, EmployeeSchemeImportService service, CancellationToken cancellationToken) =>
            {
                if (ReadRows(file, out var rows) is { } problem)
                {
                    return problem;
                }

                var result = await service.ImportAsync(rows, token, file!.FileName, cancellationToken);
                return result.Status switch
                {
                    OperationStatus.Succeeded => TypedResults.Ok(new ImportResponse(result.Value!.Imported, PreviewResponse.From(result.Value.Preview))),
                    OperationStatus.Conflict => TypedResults.Problem(
                        statusCode: StatusCodes.Status409Conflict,
                        title: result.Message,
                        extensions: result.Value is { } value
                            ? new Dictionary<string, object?> { ["preview"] = PreviewResponse.From(value.Preview) }
                            : null),
                    _ => TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: result.Errors.Count > 0 ? result.Errors[0].Message : result.Message),
                };
            })
            .DisableAntiforgery()
            .WithName("ImportEmployeeSchemes");

        return endpoints;
    }

    /// <summary>The data rows under the header row (found by its "Employee ID" and "Leave Scheme ID" cells).</summary>
    internal static IReadOnlyList<SchemeImportRow> ParseRows(IReadOnlyList<string?[]> sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        for (var header = 0; header < sheet.Count; header++)
        {
            var cells = sheet[header];
            var employee = Find(cells, EmployeeIdHeader);
            var scheme = Find(cells, LeaveSchemeIdHeader);
            if (employee < 0 || scheme < 0)
            {
                continue;
            }

            var start = Find(cells, StartDateHeader);
            return [.. sheet
                .Select((row, index) => (row, index))
                .Skip(header + 1)
                .Where(r => r.row.Any(cell => cell is not null))
                .Select(r => new SchemeImportRow(r.index + 1, r.row[employee], r.row[scheme], start >= 0 ? r.row[start] : null))];
        }

        throw new XlsxFormatException(
            $"No header row with '{EmployeeIdHeader}' and '{LeaveSchemeIdHeader}' was found on the first sheet. Use the downloaded template.");
    }

    private static int Find(string?[] cells, string header) =>
        Array.FindIndex(cells, cell => string.Equals(cell?.Trim(), header, StringComparison.OrdinalIgnoreCase));

    private static ProblemHttpResult? ReadRows(IFormFile? file, out IReadOnlyList<SchemeImportRow> rows)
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
            rows = ParseRows(XlsxReader.ReadFirstSheet(stream));
            return null;
        }
        catch (XlsxFormatException exception)
        {
            return BadRequest(exception.Message);
        }
    }

    private static List<(string Name, TableExport Table)> TemplateSheets(SchemeImportTemplate template)
    {
        string Date(DateOnly? date) => date is DateOnly d ? d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty;
        string State(EmployeeLeaveState state) => state switch
        {
            EmployeeLeaveState.NotConfigured => "Not configured",
            EmployeeLeaveState.NotEntitled => "Not entitled",
            EmployeeLeaveState.RequiresReview => "Requires review",
            _ => state.ToString(),
        };

        var employees = new TableExport(
            "Employee Leave Scheme Import",
            [
                $"Enter a {LeaveSchemeIdHeader} from the Leave Schemes sheet for each employee to assign; leave it blank to skip the employee.",
                $"{StartDateHeader} (dd/mm/yyyy) defaults to the V2 leave start date or the joining date, whichever is later" +
                    (template.V2StartDate is DateOnly v2 ? $" (V2 start: {Date(v2)})." : "."),
                "Only employees without an assignment are imported. Change existing assignments on the employee's page.",
                $"Do not change the {EmployeeIdHeader} column or the header row.",
            ],
            [EmployeeIdHeader, "Employee Number", "Employee", "Condition of Service", "V2 State", "Current Scheme", LeaveSchemeIdHeader, StartDateHeader],
            [2, 2.5, 4, 5, 2.5, 4, 2.5, 2.5],
            [.. template.Employees.Select(e => (IReadOnlyList<string>)
            [
                e.EmployeeId.ToString(CultureInfo.InvariantCulture),
                e.EmployeeNumber,
                e.FullName,
                e.ConditionOfService ?? "Not set",
                State(e.State),
                e.CurrentScheme is null ? string.Empty : $"{e.CurrentScheme} ({e.CurrentSchemeId!.Value.ToString(CultureInfo.InvariantCulture)})",
                string.Empty,
                Date(e.DefaultStartDate),
            ])]);

        var schemes = new TableExport(
            "Leave Schemes",
            ["Use the Leave Scheme ID. A scheme can only be assigned to employees with the same Condition of Service."],
            [LeaveSchemeIdHeader, "Leave Scheme", "Condition of Service", "Start Date", "End Date"],
            [2.5, 5, 5, 2.5, 2.5],
            [.. template.Schemes.Select(s => (IReadOnlyList<string>)
            [
                s.Id.ToString(CultureInfo.InvariantCulture),
                s.Description,
                template.ConditionsOfService.GetValueOrDefault(s.ConditionOfServiceId) ?? $"Condition of Service {s.ConditionOfServiceId.ToString(CultureInfo.InvariantCulture)}",
                Date(s.StartDate),
                s.EndDate == ValueRules.OpenEndDate ? "Open-ended" : Date(s.EndDate),
            ])]);

        return [("Employees", employees), ("Leave Schemes", schemes)];
    }

    private static ProblemHttpResult BadRequest(string message) => TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: message);
}

internal sealed record PreviewRowResponse(
    int RowNumber,
    int? EmployeeId,
    string? EmployeeName,
    int? LeaveSchemeId,
    string? LeaveScheme,
    DateOnly? StartDate,
    ImportRowStatus Status,
    IReadOnlyList<string> Messages);

internal sealed record PreviewResponse(string Token, int Ready, int Skipped, int Errors, int IgnoredRows, IReadOnlyList<PreviewRowResponse> Rows)
{
    public static PreviewResponse From(SchemeImportPreview preview) => new(
        preview.Token,
        preview.Ready,
        preview.Skipped,
        preview.Errors,
        preview.IgnoredRows,
        [.. preview.Rows.Select(r => new PreviewRowResponse(r.RowNumber, r.EmployeeId, r.EmployeeName, r.LeaveSchemeId, r.LeaveScheme, r.StartDate, r.Status, r.Messages))]);
}

internal sealed record ImportResponse(int Imported, PreviewResponse Preview);
