using System.Globalization;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Api.Export;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Reports;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>Reports › Leave Register (permission 3314): the register on screen, and as an Excel workbook.</summary>
internal static class LeaveRegisterEndpoints
{
    public static IEndpointRouteBuilder MapLeaveRegisterEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/reports/leave-register").WithTags("Reports")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.LeaveRegister));

        group.MapGet("/filters", async (LeaveRegisterService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetFiltersAsync(cancellationToken)))
            .WithName("GetLeaveRegisterFilters");

        group.MapGet("", async Task<IResult> (
                DateOnly from,
                DateOnly to,
                string? search,
                int? departmentId,
                int? divisionId,
                int? cycleId,
                int? leaveSchemeId,
                int? leaveTypeId,
                LeaveRegisterService service,
                CancellationToken cancellationToken) =>
            {
                var result = await service.RunAsync(
                    new LeaveRegisterQuery(from, to, search, departmentId, divisionId, cycleId, leaveSchemeId, leaveTypeId),
                    cancellationToken);
                return result.Status == OperationStatus.Succeeded
                    ? TypedResults.Ok(result.Value)
                    : LeaveCaptureEndpoints.Validation(result.Errors);
            })
            .WithName("GetLeaveRegister");

        group.MapGet("/export", async Task<IResult> (
                DateOnly from,
                DateOnly to,
                string? search,
                int? departmentId,
                int? divisionId,
                int? cycleId,
                int? leaveSchemeId,
                int? leaveTypeId,
                LeaveRegisterService service,
                CancellationToken cancellationToken) =>
            {
                var result = await service.RunAsync(
                    new LeaveRegisterQuery(from, to, search, departmentId, divisionId, cycleId, leaveSchemeId, leaveTypeId),
                    cancellationToken);
                if (result.Status != OperationStatus.Succeeded)
                {
                    return LeaveCaptureEndpoints.Validation(result.Errors);
                }

                var report = result.Value!;
                var fileName = $"leave-register-{Iso(report.From)}-to-{Iso(report.To)}.xlsx";
                return TypedResults.File(
                    XlsxWriter.Write([("Leave Register", RegisterSheet(report)), ("Balances", BalanceSheet(report))]),
                    XlsxWriter.ContentType,
                    fileName);
            })
            .WithName("ExportLeaveRegister");

        return endpoints;
    }

    /// <summary>Every line of the register: per rule the balance brought forward, its movements and the closing balance.</summary>
    internal static TableExport RegisterSheet(LeaveRegisterReport report)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var employee in report.Employees)
        {
            var facts = employee.Employee;
            foreach (var type in employee.LeaveTypes)
            {
                foreach (var rule in type.Rules)
                {
                    IReadOnlyList<string> Row(string line, DateOnly? start, DateOnly? end, string? document, string? details, DateOnly? captured, decimal? units, decimal balance) =>
                    [
                        facts.EmpCode ?? string.Empty,
                        facts.Name,
                        facts.Department ?? string.Empty,
                        facts.LeaveScheme ?? string.Empty,
                        type.Description,
                        RuleText(rule),
                        line,
                        Date(start),
                        Date(end),
                        document ?? string.Empty,
                        details ?? string.Empty,
                        Date(captured),
                        units is decimal u ? Number(u) : string.Empty,
                        Number(balance),
                        type.Unit,
                    ];

                    rows.Add(Row("Balance brought forward", report.From, null, null, null, null, null, rule.Totals.BroughtForward));
                    rows.AddRange(rule.Lines.Select(line =>
                        Row(line.Description, line.StartDate, line.EndDate, line.DocumentNumber, line.Details, line.CaptureDate, line.Units, line.Balance)));
                    rows.Add(Row("Closing balance", null, report.To, null, null, null, null, rule.Totals.Closing));
                }
            }
        }

        return new TableExport(
            Title(report),
            Subtitles(report),
            ["Employee Number", "Employee", "Department", "Leave Scheme", "Leave Type", "Deduction Priority", "Line", "Start Date", "End Date", "Document Nr", "Details", "Capture Date", "Units", "Balance", "Unit"],
            [2, 4, 4, 4, 4, 4, 3, 2, 2, 2, 5, 2, 1.5, 1.5, 1],
            rows,
            new HashSet<int> { 12, 13 });
    }

    /// <summary>One row per employee, Leave Type and rule: the balance brought forward, the movements by kind and the closing balance.</summary>
    internal static TableExport BalanceSheet(LeaveRegisterReport report)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var employee in report.Employees)
        {
            var facts = employee.Employee;
            foreach (var type in employee.LeaveTypes)
            {
                foreach (var rule in type.Rules)
                {
                    var t = rule.Totals;
                    rows.Add(
                    [
                        facts.EmpCode ?? string.Empty,
                        facts.Name,
                        facts.Department ?? string.Empty,
                        facts.Division ?? string.Empty,
                        facts.Cycle ?? string.Empty,
                        facts.LeaveScheme ?? string.Empty,
                        type.Description,
                        RuleText(rule),
                        type.Unit,
                        Number(t.BroughtForward),
                        Number(t.OpeningLoaded),
                        Number(t.Accrued),
                        Number(t.Taken),
                        Number(t.Adjusted),
                        Number(t.CarriedForward),
                        Number(t.Forfeited),
                        Number(t.Encashed),
                        Number(t.Closing),
                    ]);
                }
            }
        }

        return new TableExport(
            Title(report),
            Subtitles(report),
            ["Employee Number", "Employee", "Department", "Division", "Cycle", "Leave Scheme", "Leave Type", "Deduction Priority", "Unit",
                "Brought Forward", "Opening Balance", "Accrued", "Taken", "Adjusted", "Carried Forward", "Forfeited", "Encashed", "Closing Balance"],
            [2, 4, 4, 4, 2.5, 4, 4, 4, 1, 2, 2, 1.5, 1.5, 1.5, 2, 1.5, 1.5, 2],
            rows,
            new HashSet<int> { 9, 10, 11, 12, 13, 14, 15, 16, 17 });
    }

    private static string Title(LeaveRegisterReport report) =>
        string.IsNullOrWhiteSpace(report.OrganisationName) ? "Employee Leave Register" : $"{report.OrganisationName} - Employee Leave Register";

    private static List<string> Subtitles(LeaveRegisterReport report) =>
    [
        string.Join("   ", report.Criteria.Select(c => $"{c.Label}: {c.Value}")),
        $"Approved leave only. Leave crossing the From or To Date counts only its days inside the range. " +
            $"{report.Employees.Count} employees listed; {report.EmployeesWithoutLeave} without leave balances or movements left out. " +
            $"Printed {report.GeneratedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}.",
    ];

    private static string RuleText(RegisterRule rule) =>
        $"{rule.DeductionPriority.ToString(CultureInfo.InvariantCulture)} - {rule.Description}";

    private static string Number(decimal value) => decimal.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);

    private static string Date(DateOnly? date) => date?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
