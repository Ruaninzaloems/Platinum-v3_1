using System.Globalization;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Api.Export;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// Leave Management › Employee Leave Schemes › Convert from legacy: check (nothing saved) and convert employees'
/// legacy leave schemes into V2 assignments, or Not Entitled where no scheme exists for their Condition of Service.
/// </summary>
internal static class EmployeeLegacyConversionEndpoints
{
    public static IEndpointRouteBuilder MapEmployeeLegacyConversionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/employee-schemes/legacy-conversion").WithTags("Employee Leave Schemes")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.EmployeeSchemes));

        group.MapGet("/preview", async (EmployeeLegacyConversionService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(LegacyAssignmentPreviewResponse.From(await service.PreviewAsync(cancellationToken))))
            .WithName("PreviewEmployeeLegacyConversion");

        // The check results as Excel; filter: scheme, notEntitled or notConverted (blank = every employee checked).
        group.MapGet("/export", async (string? filter, EmployeeLegacyConversionService service, CancellationToken cancellationToken) =>
            {
                var preview = await service.PreviewAsync(cancellationToken);
                var fileName = $"employee-legacy-conversion-{service.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx";
                return TypedResults.File(XlsxWriter.Write(ExportTable(preview, filter)), XlsxWriter.ContentType, fileName);
            })
            .WithName("ExportEmployeeLegacyConversion");

        group.MapPost("", async Task<IResult> (ConvertEmployeesRequest request, EmployeeLegacyConversionService service, CancellationToken cancellationToken) =>
            {
                var result = await service.ConvertAsync(request.Token, cancellationToken);
                return result.Status switch
                {
                    OperationStatus.Succeeded => TypedResults.Ok(new LegacyAssignmentResultResponse(
                        result.Value!.Converted, LegacyAssignmentPreviewResponse.From(result.Value.Preview))),
                    OperationStatus.Conflict => TypedResults.Problem(
                        statusCode: StatusCodes.Status409Conflict,
                        title: result.Message,
                        extensions: result.Value is { } value
                            ? new Dictionary<string, object?> { ["preview"] = LegacyAssignmentPreviewResponse.From(value.Preview) }
                            : null),
                    _ => TypedResults.Problem(
                        statusCode: StatusCodes.Status400BadRequest,
                        title: result.Errors.Count > 0 ? result.Errors[0].Message : result.Message),
                };
            })
            .WithName("RunEmployeeLegacyConversion");

        return endpoints;
    }

    internal static TableExport ExportTable(LegacyAssignmentPreview preview, string? filter)
    {
        static string Date(DateOnly? date) => date is DateOnly d ? d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty;
        static bool Ready(LegacyAssignmentRow row) => row.Status == ImportRowStatus.Ready;

        var (rows, title) = filter?.Trim().ToLowerInvariant() switch
        {
            "scheme" => (preview.Rows.Where(r => Ready(r) && r.AssignmentType == AssignmentType.Scheme), "Scheme assignments"),
            "notentitled" => (preview.Rows.Where(r => Ready(r) && r.AssignmentType == AssignmentType.NotEntitled), "Not Entitled"),
            "notconverted" => (preview.Rows.Where(r => !Ready(r)), "Not converted"),
            _ => (preview.Rows, "All employees checked"),
        };

        return new TableExport(
            "Convert Employees from Legacy Leave",
            [
                $"{title}. Checked {DateTime.Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}; Leave Start Date {Date(preview.V2StartDate)}.",
                $"{preview.ReadySchemes} scheme assignments and {preview.ReadyNotEntitled} Not Entitled ready; {preview.NotConverted} not converted. " +
                    $"Left out: {preview.AlreadyAssigned} already assigned, {preview.Left} who left.",
            ],
            ["Employee Number", "Employee", "Condition of Service", "Legacy Scheme", "Converts To", "Start Date", "End Date", "Status", "Reason"],
            [2.5, 4, 5, 4, 4, 2.5, 2.5, 2.5, 8],
            [.. rows.Select(row => (IReadOnlyList<string>)
            [
                row.EmployeeNumber,
                row.FullName,
                row.ConditionOfService ?? "Not set",
                row.LegacyScheme ?? "None",
                !Ready(row) ? string.Empty : row.AssignmentType == AssignmentType.NotEntitled ? "Not Entitled" : row.LeaveScheme ?? string.Empty,
                Date(row.StartDate),
                Date(row.EndDate),
                Ready(row) ? "Ready" : "Not converted",
                string.Join(" ", row.Messages),
            ])]);
    }
}

internal sealed record ConvertEmployeesRequest(string? Token);

internal sealed record LegacyAssignmentRowResponse(
    int EmployeeId,
    string EmployeeNumber,
    string FullName,
    string? ConditionOfService,
    string? LegacyScheme,
    string? AssignmentType,
    int? LeaveSchemeId,
    string? LeaveScheme,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string Status,
    IReadOnlyList<string> Messages);

internal sealed record LegacyAssignmentPreviewResponse(
    string Token,
    DateOnly? V2StartDate,
    int ReadySchemes,
    int ReadyNotEntitled,
    int NotConverted,
    int AlreadyAssigned,
    int Left,
    IReadOnlyList<LegacyAssignmentRowResponse> Rows)
{
    public static LegacyAssignmentPreviewResponse From(LegacyAssignmentPreview preview) => new(
        preview.Token,
        preview.V2StartDate,
        preview.ReadySchemes,
        preview.ReadyNotEntitled,
        preview.NotConverted,
        preview.AlreadyAssigned,
        preview.Left,
        [.. preview.Rows.Select(row => new LegacyAssignmentRowResponse(
            row.EmployeeId,
            row.EmployeeNumber,
            row.FullName,
            row.ConditionOfService,
            row.LegacyScheme,
            row.AssignmentType?.ToString(),
            row.LeaveSchemeId,
            row.LeaveScheme,
            row.StartDate,
            row.EndDate,
            row.Status.ToString(),
            row.Messages))]);
}

internal sealed record LegacyAssignmentResultResponse(int Converted, LegacyAssignmentPreviewResponse Preview);
