using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Authorization;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Platinum.Leave.Api.Export;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using static Platinum.Leave.Application.Configuration.LeaveTypes.LeaveTypeLabels;

namespace Platinum.Leave.Api.Endpoints;

internal static class LeaveTypeEndpoints
{
    public static IEndpointRouteBuilder MapLeaveTypeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/types").WithTags("Leave Types").RequireAuthorization(LeavePolicies.For(LeavePermissions.LeaveTypes));

        group.MapGet("", async (string? search, LeaveTypeService service, CancellationToken cancellationToken) =>
            {
                var today = service.Today;
                var types = await service.SearchAsync(search, cancellationToken);
                return TypedResults.Ok(types.Select(type => LeaveTypeListItem.From(type, today)).ToList());
            })
            .WithName("SearchLeaveTypes");

        group.MapGet("/lookups", async (ILeaveTypeLookups lookups, CancellationToken cancellationToken) =>
                TypedResults.Ok(new LeaveTypeLookupsResponse(
                    await lookups.GetLeaveClassificationsAsync(cancellationToken),
                    await lookups.GetGendersAsync(cancellationToken),
                    await lookups.GetSalaryHeadsAsync(cancellationToken))))
            .WithName("GetLeaveTypeLookups");

        group.MapGet("/{id:int}", async Task<IResult> (int id, LeaveTypeService service, IUserDirectory users, CancellationToken cancellationToken) =>
                await service.GetAsync(id, cancellationToken) is { } type
                    ? TypedResults.Ok(await LeaveTypeResponse.FromAsync(type, service, users, cancellationToken))
                    : NotFound("The leave type does not exist."))
            .WithName("GetLeaveType");

        group.MapPost("", async Task<IResult> (LeaveTypeRequest request, LeaveTypeService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var result = await service.CreateAsync(request.ToDetails(), cancellationToken);
                return await ToResultAsync(result, service, users, created: true, cancellationToken);
            })
            .WithName("CreateLeaveType");

        group.MapPut("/{id:int}", async Task<IResult> (int id, LeaveTypeRequest request, LeaveTypeService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (request.Version is not long version)
                {
                    return MissingVersion();
                }

                var result = await service.UpdateAsync(id, version, request.ToDetails(), cancellationToken);
                return await ToResultAsync(result, service, users, created: false, cancellationToken);
            })
            .WithName("UpdateLeaveType");

        group.MapPost("/{id:int}/rules", async Task<IResult> (int id, LeaveTypeRuleRequest request, LeaveTypeService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var result = await service.AddRuleAsync(id, request.ToDetails(), cancellationToken);
                return await ToResultAsync(result, service, users, created: false, cancellationToken);
            })
            .WithName("AddLeaveTypeRule");

        group.MapPut("/{id:int}/rules/{ruleId:int}", async Task<IResult> (
                int id,
                int ruleId,
                LeaveTypeRuleRequest request,
                LeaveTypeService service,
                IUserDirectory users,
                CancellationToken cancellationToken) =>
            {
                if (request.Version is not long version)
                {
                    return MissingVersion();
                }

                var result = await service.UpdateRuleAsync(id, ruleId, version, request.ToDetails(), cancellationToken);
                return await ToResultAsync(result, service, users, created: false, cancellationToken);
            })
            .WithName("UpdateLeaveTypeRule");

        group.MapDelete("/{id:int}/rules/{ruleId:int}", async Task<IResult> (
                int id,
                int ruleId,
                long? version,
                LeaveTypeService service,
                IUserDirectory users,
                CancellationToken cancellationToken) =>
            {
                if (version is not long expected)
                {
                    return MissingVersion();
                }

                var result = await service.DeleteRuleAsync(id, ruleId, expected, cancellationToken);
                return await ToResultAsync(result, service, users, created: false, cancellationToken);
            })
            .WithName("DeleteLeaveTypeRule");

        group.MapGet("/{id:int}/history", async Task<IResult> (int id, LeaveTypeService service, CancellationToken cancellationToken) =>
                await service.GetHistoryAsync(id, cancellationToken) is { } entries
                    ? TypedResults.Ok(entries)
                    : NotFound("The leave type does not exist."))
            .WithName("GetLeaveTypeHistory");

        group.MapGet("/{id:int}/rules/history", async Task<IResult> (int id, LeaveTypeService service, CancellationToken cancellationToken) =>
                await service.GetRuleHistoryAsync(id, cancellationToken) is { } entries
                    ? TypedResults.Ok(entries)
                    : NotFound("The leave type does not exist."))
            .WithName("GetLeaveTypeRuleHistory");

        group.MapGet("/{id:int}/rules/export", async Task<IResult> (int id, string? format, LeaveTypeService service, CancellationToken cancellationToken) =>
            {
                var pdf = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase);
                if (!pdf && !string.Equals(format, "xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Choose an export format of xlsx or pdf.");
                }

                if (await service.GetAsync(id, cancellationToken) is not { } type)
                {
                    return NotFound("The leave type does not exist.");
                }

                var table = LeaveTypeRulesExport.Build(type, service.Today);
                var fileName = LeaveTypeRulesExport.FileName(type, pdf ? "pdf" : "xlsx");
                return pdf
                    ? TypedResults.File(PdfTableWriter.Write(table), PdfTableWriter.ContentType, fileName)
                    : TypedResults.File(XlsxWriter.Write(table), XlsxWriter.ContentType, fileName);
            })
            .WithName("ExportLeaveTypeRules");

        return endpoints;
    }

    private static async Task<IResult> ToResultAsync(
        OperationResult<LeaveType> result,
        LeaveTypeService service,
        IUserDirectory users,
        bool created,
        CancellationToken cancellationToken)
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                var response = await LeaveTypeResponse.FromAsync(result.Value!, service, users, cancellationToken);
                return created
                    ? TypedResults.Created($"/api/leave/types/{response.Id.ToString(CultureInfo.InvariantCulture)}", response)
                    : TypedResults.Ok(response);
            case OperationStatus.Invalid:
                return TypedResults.ValidationProblem(result.Errors
                    .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
                    .ToDictionary(errors => errors.Key, errors => errors.Select(error => error.Message).ToArray()));
            case OperationStatus.Conflict:
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message);
            default:
                return NotFound(result.Message ?? "The leave type does not exist.");
        }
    }

    private static ProblemHttpResult NotFound(string message) => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: message);

    private static ProblemHttpResult MissingVersion() =>
        TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The record version is missing. Reload the page and try again.");
}

/// <summary>The deduction-priority grid as an export table: the V3 "Leave Type Rules Grid" columns.</summary>
internal static class LeaveTypeRulesExport
{
    public static TableExport Build(LeaveType type, DateOnly today)
    {
        var unit = UnitWord(type.BalanceUnit);
        var headers = new List<string>
        {
            "Deduction Priority",
            "Deduction Priority Description",
            "Start Period",
            "End Period",
            "Period Interval",
            $"Accrual ({unit})",
            "Accrual Interval",
            "Per Days/Hours Worked",
            "Enable Pro-Rata Accrual",
            "Enable Pro-Rata on Termination",
            $"Max Accumulation ({unit})",
            "Allow Carry Forward",
            $"Maximum Carry Forward ({unit})",
            "Carry Forward Expiry Period (Days)",
            "Forfeit Unused Leave",
            $"Carry Forward Balance Threshold ({unit})",
            "Leave Entitlement",
            "Commitment",
            "Start Date",
            "End Date",
        };
        double[] weights = [1.2, 3, 1, 1, 1.1, 1.2, 1.2, 1.2, 1.1, 1.3, 1.3, 1.1, 1.4, 1.4, 1.1, 1.6, 1.2, 1.1, 1.3, 1.3];

        var rows = type.Rules
            .OrderBy(rule => rule.DeductionPriority)
            .ThenBy(rule => rule.StartDate)
            .Select(rule => (IReadOnlyList<string>)
            [
                Number(rule.DeductionPriority),
                rule.Description,
                Number(rule.ServiceFrom),
                Number(rule.ServiceTo) ?? "No limit",
                Of(rule.ServiceUnit),
                Number(rule.AccrualAmount),
                Of(rule.AccrualInterval),
                rule.AccrualPerUnitsWorked is decimal per ? $"{Number(per)} {WorkedUnitWord(rule.AccrualInterval)}" : string.Empty,
                YesNo(rule.ProRataAccrual),
                YesNo(rule.ProRataOnTermination),
                Number(rule.MaxAccumulation) ?? string.Empty,
                YesNo(rule.AllowCarryForward),
                Number(rule.MaxCarryForward) ?? string.Empty,
                Number(rule.CarryForwardExpiryDays) ?? string.Empty,
                YesNo(rule.ForfeitUnusedLeave),
                Number(rule.CarryForwardBalanceThreshold) ?? string.Empty,
                Of(rule.PaymentType),
                YesNo(rule.Commitment),
                Date(rule.StartDate),
                EndDate(rule.EndDate),
            ])
            .ToList();

        var subtitles = new List<string>
        {
            $"Leave Type: {type.Description}   |   Leave Base Type: {Of(type.LeaveBaseType)}   |   Balance Unit: {Of(type.BalanceUnit)}",
            $"Type Max Accumulation: {Number(type.MaxAccumulation) ?? "Not set (rule values apply)"}   |   Exported: {Date(today)}",
        };

        return new TableExport("Leave Type Deduction Priorities", subtitles, headers, weights, rows);
    }

    public static string FileName(LeaveType type, string extension)
    {
        var safe = new string(type.Description.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        return $"leave-type-{(safe.Length == 0 ? type.Id.ToString(CultureInfo.InvariantCulture) : safe)}-deduction-priorities.{extension}";
    }
}
