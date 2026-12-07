using System.Globalization;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Api.Export;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Reports;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// Reports › Leave Reports (permission 3316): Captured Leave Transactions, Leave Transaction Status, Leave Taken, Leave
/// Taken on a Monday and Leave Balance, on screen and as Excel. {report} is a key of <see cref="LeaveReportsService.Keys"/>.
/// The Leave Register keeps its own routes (/leave-register, permission 3314), which take precedence.
/// </summary>
internal static class LeaveReportEndpoints
{
    public static IEndpointRouteBuilder MapLeaveReportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/reports").WithTags("Reports")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.LeaveReports));

        group.MapGet("/filters", async (LeaveReportsService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetFiltersAsync(cancellationToken)))
            .WithName("GetLeaveReportFilters");

        group.MapGet("/{report}", async Task<IResult> (
                string report,
                DateOnly? from,
                DateOnly to,
                string? search,
                int? departmentId,
                int? divisionId,
                int? cycleId,
                int? leaveSchemeId,
                int? leaveTypeId,
                string? status,
                LeaveReportsService service,
                CancellationToken cancellationToken) =>
            {
                if (!LeaveReportsService.Keys.TryGetValue(report, out var kind))
                {
                    return TypedResults.NotFound();
                }

                var result = await service.RunAsync(
                    new LeaveReportQuery(kind, from ?? to, to, search, departmentId, divisionId, cycleId, leaveSchemeId, leaveTypeId, status),
                    cancellationToken);
                return result.Status == OperationStatus.Succeeded
                    ? TypedResults.Ok(result.Value)
                    : LeaveCaptureEndpoints.Validation(result.Errors);
            })
            .WithName("GetLeaveReport");

        group.MapGet("/{report}/export", async Task<IResult> (
                string report,
                DateOnly? from,
                DateOnly to,
                string? search,
                int? departmentId,
                int? divisionId,
                int? cycleId,
                int? leaveSchemeId,
                int? leaveTypeId,
                string? status,
                LeaveReportsService service,
                CancellationToken cancellationToken) =>
            {
                if (!LeaveReportsService.Keys.TryGetValue(report, out var kind))
                {
                    return TypedResults.NotFound();
                }

                var result = await service.RunAsync(
                    new LeaveReportQuery(kind, from ?? to, to, search, departmentId, divisionId, cycleId, leaveSchemeId, leaveTypeId, status),
                    cancellationToken);
                if (result.Status != OperationStatus.Succeeded)
                {
                    return LeaveCaptureEndpoints.Validation(result.Errors);
                }

                var value = result.Value!;
                var dates = kind == LeaveReportKind.LeaveBalance
                    ? $"as-at-{Iso(to)}"
                    : $"{Iso(from ?? to)}-to-{Iso(to)}";
                var sheets = new List<(string, TableExport)> { (Sheet(value.Title), Table(value)) };
                if (value.Totals.Count > 0)
                {
                    sheets.Add(("Totals", Totals(value)));
                }

                return TypedResults.File(XlsxWriter.Write(sheets), XlsxWriter.ContentType, $"{value.Key}-{dates}.xlsx");
            })
            .WithName("ExportLeaveReport");

        return endpoints;
    }

    /// <summary>The report's rows as text, numbers as real Excel numbers.</summary>
    internal static TableExport Table(LeaveReport report)
    {
        var rows = report.Rows
            .Select(row => (IReadOnlyList<string>)[.. report.Columns.Select(column => Cell(row.GetValueOrDefault(column.Key)))])
            .ToList();
        var numeric = report.Columns
            .Select((column, index) => (column, index))
            .Where(c => c.column.Type == "number")
            .Select(c => c.index)
            .ToHashSet();

        return new TableExport(
            Title(report),
            Subtitles(report),
            [.. report.Columns.Select(c => c.Label)],
            [.. report.Columns.Select(c => c.Width)],
            rows,
            numeric);
    }

    internal static TableExport Totals(LeaveReport report) => new(
        Title(report),
        Subtitles(report),
        ["Leave Type", "Unit", "Rows", "Employees", report.TotalsLabel ?? "Total"],
        [4, 1, 1.5, 1.5, 2],
        [.. report.Totals.Select(t => (IReadOnlyList<string>)
        [
            t.LeaveType,
            t.Unit,
            t.Rows.ToString(CultureInfo.InvariantCulture),
            t.Employees.ToString(CultureInfo.InvariantCulture),
            Number(t.Units),
        ])],
        new HashSet<int> { 2, 3, 4 });

    private static string Title(LeaveReport report) =>
        string.IsNullOrWhiteSpace(report.OrganisationName) ? report.Title : $"{report.OrganisationName} - {report.Title}";

    private static List<string> Subtitles(LeaveReport report) =>
    [
        string.Join("   ", report.Criteria.Select(c => $"{c.Label}: {c.Value}")),
        .. report.Notes,
        $"{report.Rows.Count.ToString(CultureInfo.InvariantCulture)} rows. Printed {report.GeneratedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}.",
    ];

    /// <summary>Excel sheet names are at most 31 characters.</summary>
    private static string Sheet(string title) => title.Length <= 31 ? title : title[..31];

    private static string Cell(object? value) => value switch
    {
        null => string.Empty,
        decimal number => Number(number),
        DateOnly date => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static string Number(decimal value) => decimal.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
