using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Application.SchemeChanges;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.SchemeChanges;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// Leave Management › Employee Leave Schemes › Change Scheme: /api/leave/scheme-changes (Platinum Leave - Scheme
/// Changes, 3315). A scheme change moves an employee to another scheme or to Not Entitled from an effective date and
/// says what happens to the balances of the Leave Types they lose. Saved as a draft, submitted for approval (approval
/// transaction type 7), and posted on final approval; approvers act on it from My Approvals.
/// </summary>
internal static class SchemeChangeEndpoints
{
    private const string BasePath = "/api/leave/scheme-changes";

    public static IEndpointRouteBuilder MapSchemeChangeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(BasePath).WithTags("Scheme Changes")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.SchemeChanges));

        group.MapGet("/", async (int? employeeId, SchemeChangeService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ListAsync(employeeId, cancellationToken)))
            .WithName("SearchSchemeChanges");

        // What a new change for the employee starts from: the assignment it would replace.
        // What a change for the employee starts from: the employee, the assignment it would replace, the schemes it may
        // move to (only those for the employee's Condition of Service can be chosen), and an open change if there is one.
        group.MapGet("/employees/{employeeId:int}/start", async Task<IResult> (
                int employeeId, SchemeChangeService service, ISchemeChangeRepository changes, IEmployeeLeaveDataReader employees, CancellationToken cancellationToken) =>
            {
                if (await service.StartAsync(employeeId, cancellationToken) is not { } impact)
                {
                    return NotFound("The employee does not exist.");
                }

                var data = await employees.LoadForEmployeeAsync(employeeId, cancellationToken);
                var employee = data.Employees[0];
                var open = await changes.GetOpenAsync(employeeId, cancellationToken);
                return TypedResults.Ok(new SchemeChangeStartResponse(
                    employee.Id,
                    employee.EmpCode,
                    employee.FullName,
                    employee.ConditionOfService,
                    employee.JoiningDate,
                    employee.EndDate,
                    impact,
                    [.. data.Schemes
                        .OrderBy(s => s.Description, StringComparer.OrdinalIgnoreCase)
                        .Select(s => new SchemeChangeSchemeOption(s.Id, s.Description, s.StartDate, s.EndDate == ValueRules.OpenEndDate ? null : s.EndDate,
                            s.ConditionOfServiceId == employee.ConditionOfServiceId))],
                    open?.Id));
            })
            .WithName("StartSchemeChange");

        // The impact of the values entered (nothing is saved).
        group.MapPost("/employees/{employeeId:int}/preview", async Task<IResult> (int employeeId, SchemeChangeInput input, SchemeChangeService service, CancellationToken cancellationToken) =>
                await service.PreviewAsync(employeeId, input.ToDetails(), input.SchemeChangeId, cancellationToken) is { } impact
                    ? TypedResults.Ok(impact)
                    : NotFound("The employee does not exist."))
            .WithName("PreviewSchemeChange");

        group.MapPost("/", async Task<IResult> (NewSchemeChangeInput input, SchemeChangeService service, CancellationToken cancellationToken) =>
            {
                if (input.EmployeeId is not int employeeId)
                {
                    return LeaveCaptureEndpoints.Validation([new FieldError("EmployeeId", "Employee is required.")]);
                }

                return await SavedAsync(await service.CreateAsync(employeeId, input.ToDetails(), cancellationToken), service, created: true, cancellationToken);
            })
            .WithName("CreateSchemeChange");

        group.MapGet("/{id:int}", async Task<IResult> (int id, SchemeChangeService service, CancellationToken cancellationToken) =>
                await service.GetAsync(id, cancellationToken) is { } detail ? TypedResults.Ok(SchemeChangeResponse.From(detail)) : NotFound("The scheme change does not exist."))
            .WithName("GetSchemeChange");

        group.MapPut("/{id:int}", async Task<IResult> (int id, SchemeChangeInput input, SchemeChangeService service, CancellationToken cancellationToken) =>
                input.Version is long version
                    ? await SavedAsync(await service.UpdateAsync(id, version, input.ToDetails(), cancellationToken), service, created: false, cancellationToken)
                    : MissingVersion())
            .WithName("UpdateSchemeChange");

        group.MapPost("/{id:int}/submit", async Task<IResult> (int id, SubmitTransactionInput input, SchemeChangeService service, CancellationToken cancellationToken) =>
                input.Version is long version
                    ? await SavedAsync(await service.SubmitAsync(id, version, cancellationToken), service, created: false, cancellationToken)
                    : MissingVersion())
            .WithName("SubmitSchemeChange");

        group.MapPost("/{id:int}/cancel", async Task<IResult> (int id, CancelLeaveRequestInput input, SchemeChangeService service, CancellationToken cancellationToken) =>
                input.Version is long version
                    ? await SavedAsync(await service.CancelAsync(id, version, input.Reason, cancellationToken), service, created: false, cancellationToken)
                    : MissingVersion())
            .WithName("CancelSchemeChange");

        group.MapGet("/{id:int}/history", async Task<IResult> (int id, SchemeChangeService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (await service.GetHistoryAsync(id, cancellationToken) is not { } history)
                {
                    return NotFound("The scheme change does not exist.");
                }

                var names = await users.GetDisplayNamesAsync(history.Select(h => h.ChangedBy).Distinct(), cancellationToken);
                return TypedResults.Ok(history
                    .OrderByDescending(h => h.ChangedDate).ThenByDescending(h => h.Id)
                    .Select(h => new SchemeChangeHistoryResponse(h.Id, h.ChangeType, h.Status, h.ToAssignmentType, h.ToLeaveSchemeId, h.EffectiveDate, h.Reason,
                        h.Decisions, h.ChangeReason, h.ChangedBy, names.GetValueOrDefault(h.ChangedBy), h.ChangedDate))
                    .ToList());
            })
            .WithName("GetSchemeChangeHistory");

        return endpoints;
    }

    private static async Task<IResult> SavedAsync(OperationResult<SchemeChange> result, SchemeChangeService service, bool created, CancellationToken cancellationToken)
    {
        if (result.Status != OperationStatus.Succeeded)
        {
            return LeaveCaptureEndpoints.ToResult(result, change => change);
        }

        var detail = await service.GetAsync(result.Value!.Id, cancellationToken);
        var response = SchemeChangeResponse.From(detail!);
        return created
            ? TypedResults.Created($"{BasePath}/{response.Id.ToString(CultureInfo.InvariantCulture)}", response)
            : TypedResults.Ok(response);
    }

    private static ProblemHttpResult MissingVersion() =>
        TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The record version is missing. Reload the page and try again.");

    private static ProblemHttpResult NotFound(string message) => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: message);
}

// ---- JSON contracts ---------------------------------------------------------------------------------------------------

/// <param name="MatchesConditionOfService">Only these may be chosen (the employee's current Condition of Service).</param>
internal sealed record SchemeChangeSchemeOption(int Id, string Description, DateOnly StartDate, DateOnly? EndDate, bool MatchesConditionOfService);

/// <param name="OpenSchemeChangeId">The employee's Draft or Submitted change, if any (only one may be open).</param>
internal sealed record SchemeChangeStartResponse(
    int EmployeeId,
    string? EmpCode,
    string EmployeeName,
    string? ConditionOfService,
    DateOnly? JoiningDate,
    DateOnly? EndDate,
    SchemeChangeImpact Impact,
    IReadOnlyList<SchemeChangeSchemeOption> Schemes,
    int? OpenSchemeChangeId);

/// <summary>A decision for one ending or new Leave Type.</summary>
internal sealed record SchemeChangeDecisionInputDto(int LeaveTypeId, SchemeChangeAction? Action, int? TargetLeaveTypeId, DateOnly? CycleStartDate);

/// <param name="SchemeChangeId">The draft being edited (preview only).</param>
internal sealed record SchemeChangeInput(
    long? Version,
    int? SchemeChangeId,
    AssignmentType? ToAssignmentType,
    int? ToLeaveSchemeId,
    DateOnly? EffectiveDate,
    string? Reason,
    IReadOnlyList<SchemeChangeDecisionInputDto>? Decisions)
{
    public SchemeChangeDetails ToDetails() => new(
        ToAssignmentType,
        ToLeaveSchemeId,
        EffectiveDate,
        Reason,
        [.. (Decisions ?? []).Select(d => new SchemeChangeDecisionInput(d.LeaveTypeId, d.Action, d.TargetLeaveTypeId, d.CycleStartDate))]);
}

internal sealed record NewSchemeChangeInput(
    int? EmployeeId,
    AssignmentType? ToAssignmentType,
    int? ToLeaveSchemeId,
    DateOnly? EffectiveDate,
    string? Reason,
    IReadOnlyList<SchemeChangeDecisionInputDto>? Decisions)
{
    public SchemeChangeDetails ToDetails() =>
        new SchemeChangeInput(null, null, ToAssignmentType, ToLeaveSchemeId, EffectiveDate, Reason, Decisions).ToDetails();
}

internal sealed record SchemeChangeResponse(
    int Id,
    string DocumentNumber,
    long Version,
    int EmployeeId,
    string? EmpCode,
    string EmployeeName,
    int FromAssignmentId,
    AssignmentType ToAssignmentType,
    int? ToLeaveSchemeId,
    string? ToScheme,
    DateOnly EffectiveDate,
    string Reason,
    LeaveRequestStatus Status,
    int? NewAssignmentId,
    DateTime? SubmittedDate,
    DateTime? DecisionDate,
    string? DecisionReason,
    DateTime? CancelledDate,
    string? CancellationReason,
    int CreatedBy,
    string? CreatedByName,
    DateTime CreatedDate,
    IReadOnlyList<SchemeChangeDecision> Decisions,
    SchemeChangeImpact Impact,
    bool MayEdit,
    bool MaySubmit,
    bool MayCancel)
{
    public static SchemeChangeResponse From(SchemeChangeDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);
        var c = detail.Change;
        return new SchemeChangeResponse(c.Id, c.DocumentNumber, c.Version, c.EmployeeId, detail.EmpCode, detail.EmployeeName, c.FromAssignmentId,
            c.ToAssignmentType, c.ToLeaveSchemeId, detail.ToScheme, c.EffectiveDate, c.Reason, c.Status, c.NewAssignmentId, c.SubmittedDate,
            c.DecisionDate, c.DecisionReason, c.CancelledDate, c.CancellationReason, c.CreatedBy, detail.CreatedByName, c.CreatedDate,
            c.Decisions, detail.Impact, detail.MayEdit, detail.MaySubmit, detail.MayCancel);
    }
}

internal sealed record SchemeChangeHistoryResponse(
    long Id,
    SchemeChangeChangeType ChangeType,
    LeaveRequestStatus Status,
    AssignmentType ToAssignmentType,
    int? ToLeaveSchemeId,
    DateOnly EffectiveDate,
    string Reason,
    string? Decisions,
    string? ChangeReason,
    int ChangedBy,
    string? ChangedByName,
    DateTime ChangedDate);
