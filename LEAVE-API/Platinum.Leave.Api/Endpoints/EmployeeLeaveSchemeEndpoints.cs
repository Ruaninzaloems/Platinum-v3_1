using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Authorization;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>Leave Management › Employee Leave Schemes (phase 1: read-only).</summary>
internal static class EmployeeLeaveSchemeEndpoints
{
    public static IEndpointRouteBuilder MapEmployeeLeaveSchemeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/employee-schemes").WithTags("Employee Leave Schemes").RequireAuthorization(LeavePolicies.For(LeavePermissions.EmployeeSchemes));

        group.MapGet("", async (EmployeeLeaveSchemeService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(EmployeeLeaveOverviewResponse.From(await service.GetOverviewAsync(cancellationToken))))
            .WithName("GetEmployeeLeaveSchemes");

        // "Check employee assignments": re-evaluates every employee now and summarises the outcome. Read-only.
        group.MapPost("/check", async (EmployeeLeaveSchemeService service, TimeProvider timeProvider, CancellationToken cancellationToken) =>
            {
                var overview = await service.GetOverviewAsync(cancellationToken);
                return TypedResults.Ok(new EmployeeLeaveCheckResponse(
                    timeProvider.GetUtcNow().UtcDateTime,
                    EmployeeLeaveSummary.From(overview.Rows),
                    EmployeeLeaveOverviewResponse.From(overview)));
            })
            .WithName("CheckEmployeeLeaveSchemes");

        group.MapGet("/{employeeId:int}", async Task<IResult> (int employeeId, EmployeeAssignmentService service, IUserDirectory users, ILeaveTypeLookups lookups, CancellationToken cancellationToken) =>
                await service.GetDetailAsync(employeeId, cancellationToken) is { } detail
                    ? TypedResults.Ok(await EmployeeAssignmentDetailResponse.FromAsync(detail, users, lookups, cancellationToken))
                    : NotFound("The employee does not exist."))
            .WithName("GetEmployeeLeaveAssignments");

        // The Leave Balances tab: every Leave Type the employee is entitled to, per deduction priority. Read-only.
        group.MapGet("/{employeeId:int}/balances", async Task<IResult> (int employeeId, LeaveCaptureService capture, CancellationToken cancellationToken) =>
                await capture.GetContextAsync(employeeId, cancellationToken) is { Status: OperationStatus.Succeeded, Value: { } context }
                    ? TypedResults.Ok(EmployeeBalancesResponse.From(context))
                    : NotFound("The employee does not exist."))
            .WithName("GetEmployeeLeaveBalances");

        group.MapGet("/{employeeId:int}/history", async Task<IResult> (int employeeId, EmployeeAssignmentService service, CancellationToken cancellationToken) =>
                await service.GetHistoryAsync(employeeId, cancellationToken) is { } entries
                    ? TypedResults.Ok(entries)
                    : NotFound("The employee does not exist."))
            .WithName("GetEmployeeLeaveAssignmentHistory");

        group.MapPost("/{employeeId:int}/assignments", async Task<IResult> (int employeeId, AssignmentRequest request, EmployeeAssignmentService service, IUserDirectory users, ILeaveTypeLookups lookups, CancellationToken cancellationToken) =>
                await ToResultAsync(await service.CreateAsync(employeeId, request.ToDetails(), cancellationToken), employeeId, service, users, lookups, created: true, cancellationToken))
            .WithName("CreateEmployeeLeaveAssignment");

        group.MapPut("/{employeeId:int}/assignments/{assignmentId:int}", async Task<IResult> (int employeeId, int assignmentId, AssignmentRequest request, EmployeeAssignmentService service, IUserDirectory users, ILeaveTypeLookups lookups, CancellationToken cancellationToken) =>
            {
                if (request.Version is not long version)
                {
                    return BadRequest("The record version is missing. Reload the employee and try again.");
                }

                var result = await service.CorrectAsync(
                    employeeId, assignmentId, version, request.ToDetails(), request.ChangeReason,
                    ExtrasConfirmationRequest.ToConfirmation(request.Confirmation), cancellationToken);
                return await ToResultAsync(result, employeeId, service, users, lookups, created: false, cancellationToken);
            })
            .WithName("CorrectEmployeeLeaveAssignment");

        group.MapPost("/{employeeId:int}/assignments/{assignmentId:int}/cancel", async Task<IResult> (int employeeId, int assignmentId, CancelAssignmentRequest request, EmployeeAssignmentService service, IUserDirectory users, ILeaveTypeLookups lookups, CancellationToken cancellationToken) =>
            {
                if (request.Version is not long version)
                {
                    return BadRequest("The record version is missing. Reload the employee and try again.");
                }

                var result = await service.CancelAsync(employeeId, assignmentId, version, request.ChangeReason, cancellationToken);
                return await ToResultAsync(result, employeeId, service, users, lookups, created: false, cancellationToken);
            })
            .WithName("CancelEmployeeLeaveAssignment");

        group.MapGet("/{employeeId:int}/extras/history", async Task<IResult> (int employeeId, EmployeeAssignmentService service, CancellationToken cancellationToken) =>
                await service.GetExtraHistoryAsync(employeeId, cancellationToken) is { } entries
                    ? TypedResults.Ok(entries)
                    : NotFound("The employee does not exist."))
            .WithName("GetEmployeeExtraLeaveTypeHistory");

        group.MapPost("/{employeeId:int}/extras", async Task<IResult> (int employeeId, ExtraLeaveTypeRequest request, EmployeeExtraLeaveTypeService extras, EmployeeAssignmentService service, IUserDirectory users, ILeaveTypeLookups lookups, CancellationToken cancellationToken) =>
                await ToResultAsync(
                    await extras.CreateAsync(employeeId, request.ToDetails(), ExtrasConfirmationRequest.ToConfirmation(request.Confirmation), cancellationToken),
                    employeeId, service, users, lookups, created: true, cancellationToken))
            .WithName("CreateEmployeeExtraLeaveType");

        group.MapPut("/{employeeId:int}/extras/{extraId:int}", async Task<IResult> (int employeeId, int extraId, ExtraLeaveTypeRequest request, EmployeeExtraLeaveTypeService extras, EmployeeAssignmentService service, IUserDirectory users, ILeaveTypeLookups lookups, CancellationToken cancellationToken) =>
            {
                if (request.Version is not long version)
                {
                    return BadRequest("The record version is missing. Reload the employee and try again.");
                }

                var result = await extras.CorrectAsync(
                    employeeId, extraId, version, request.ToDetails(), request.ChangeReason,
                    ExtrasConfirmationRequest.ToConfirmation(request.Confirmation), cancellationToken);
                return await ToResultAsync(result, employeeId, service, users, lookups, created: false, cancellationToken);
            })
            .WithName("CorrectEmployeeExtraLeaveType");

        group.MapPost("/{employeeId:int}/extras/{extraId:int}/cancel", async Task<IResult> (int employeeId, int extraId, CancelAssignmentRequest request, EmployeeExtraLeaveTypeService extras, EmployeeAssignmentService service, IUserDirectory users, ILeaveTypeLookups lookups, CancellationToken cancellationToken) =>
            {
                if (request.Version is not long version)
                {
                    return BadRequest("The record version is missing. Reload the employee and try again.");
                }

                var result = await extras.CancelAsync(employeeId, extraId, version, request.ChangeReason, cancellationToken);
                return await ToResultAsync(result, employeeId, service, users, lookups, created: false, cancellationToken);
            })
            .WithName("CancelEmployeeExtraLeaveType");

        return endpoints;
    }

    /// <summary>Success returns the refreshed employee detail, so the page shows the re-evaluated state.</summary>
    private static async Task<IResult> ToResultAsync<T>(
        OperationResult<T> result,
        int employeeId,
        EmployeeAssignmentService service,
        IUserDirectory users,
        ILeaveTypeLookups lookups,
        bool created,
        CancellationToken cancellationToken)
        where T : class
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                var detail = await service.GetDetailAsync(employeeId, cancellationToken);
                var response = await EmployeeAssignmentDetailResponse.FromAsync(detail!, users, lookups, cancellationToken);
                return created
                    ? TypedResults.Created($"/api/leave/employee-schemes/{employeeId.ToString(CultureInfo.InvariantCulture)}", response)
                    : TypedResults.Ok(response);
            case OperationStatus.Invalid:
                return TypedResults.ValidationProblem(result.Errors
                    .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
                    .ToDictionary(errors => errors.Key, errors => errors.Select(error => error.Message).ToArray()));
            case OperationStatus.Conflict:
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message);
            case OperationStatus.ConfirmationRequired:
                return ExtrasImpactResults.ConfirmationRequired(result);
            default:
                return NotFound(result.Message ?? "The record does not exist.");
        }
    }

    private static ProblemHttpResult NotFound(string message) => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: message);

    private static ProblemHttpResult BadRequest(string message) => TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: message);
}

/// <summary>Create or correct an assignment. A null endDate means open-ended; version and changeReason are for corrections.</summary>
internal sealed record AssignmentRequest(
    long? Version,
    AssignmentType? AssignmentType,
    int? LeaveSchemeId,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string? Reason,
    string? ChangeReason,
    ExtrasConfirmationRequest? Confirmation = null)
{
    public AssignmentDetails ToDetails() => new(AssignmentType, LeaveSchemeId, StartDate, EndDate, Reason);
}

/// <summary>Create or correct an additional Leave Type. A null endDate means open-ended; version and changeReason are for corrections.</summary>
internal sealed record ExtraLeaveTypeRequest(
    long? Version,
    int? LeaveTypeId,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string? Reason,
    string? ChangeReason,
    ExtrasConfirmationRequest? Confirmation = null)
{
    public ExtraLeaveTypeDetails ToDetails() => new(LeaveTypeId, StartDate, EndDate, Reason);
}

/// <param name="SupersededBy">The scheme that provides the Leave Type for a Superseded row.</param>
internal sealed record ExtraRowResponse(
    int Id,
    long Version,
    int LeaveTypeId,
    string LeaveType,
    string? Abbreviation,
    string? Color,
    DateOnly StartDate,
    DateOnly? EndDate,
    string Reason,
    AssignmentStatus Status,
    string? SupersededBy,
    int? SplitFromId,
    bool IsCurrent,
    int CreatedBy,
    string? CreatedByName,
    DateTime CreatedDate,
    int? ModifiedBy,
    string? ModifiedByName,
    DateTime? ModifiedDate);

/// <param name="AppliesToEmployee">False when the Leave Type is limited to another gender (it cannot be added).</param>
internal sealed record ExtraLeaveTypeOptionResponse(
    int Id,
    string Description,
    DateOnly StartDate,
    DateOnly? EndDate,
    bool AppliesToEmployee,
    string? Abbreviation,
    string? Color);

internal sealed record CancelAssignmentRequest(long? Version, string? ChangeReason);

/// <summary>An employee's balances today (posted ledger entries, approved future leave included, less pending).</summary>
internal sealed record EmployeeBalancesResponse(DateOnly? LeaveStartDate, IReadOnlyList<string> Notices, IReadOnlyList<EmployeeBalanceTypeResponse> LeaveTypes)
{
    public static EmployeeBalancesResponse From(CaptureContext context) => new(
        context.LeaveStartDate,
        context.Notices,
        [.. context.LeaveTypes.OrderBy(t => t.Description, StringComparer.OrdinalIgnoreCase).Select(t =>
            new EmployeeBalanceTypeResponse(t.Id, t.Description, t.BalanceUnit, t.AllowNegativeBalance, t.NegativeBalanceLimit, t.Balances))]);
}

internal sealed record EmployeeBalanceTypeResponse(
    int Id,
    string Description,
    BalanceUnit BalanceUnit,
    bool AllowNegativeBalance,
    decimal? NegativeBalanceLimit,
    IReadOnlyList<RuleBalance> Balances);

internal sealed record AssignmentRowResponse(
    int Id,
    long Version,
    AssignmentType AssignmentType,
    int? LeaveSchemeId,
    string? LeaveScheme,
    DateOnly StartDate,
    DateOnly? EndDate,
    string? Reason,
    AssignmentStatus Status,
    int CreatedBy,
    string? CreatedByName,
    DateTime CreatedDate,
    int? ModifiedBy,
    string? ModifiedByName,
    DateTime? ModifiedDate);

/// <param name="MatchesConditionOfService">Only these may be chosen (no override of the Condition of Service check).</param>
internal sealed record AssignableSchemeResponse(
    int Id,
    string Description,
    int ConditionOfServiceId,
    DateOnly StartDate,
    DateOnly? EndDate,
    bool MatchesConditionOfService);

/// <param name="DirectChangesAllowed">False once V2 balances/transactions exist (or cannot be checked): use the transition workflow.</param>
internal sealed record EmployeeAssignmentDetailResponse(
    EmployeeLeaveItem Employee,
    IReadOnlyList<AssignmentRowResponse> Assignments,
    IReadOnlyList<AssignableSchemeResponse> Schemes,
    ProcessingModeResponse Mode,
    DateOnly? V2StartDate,
    DateOnly Today,
    bool DirectChangesAllowed,
    string? DirectChangesMessage,
    IReadOnlyList<SchemeLeaveTypeResponse> SchemeLeaveTypes,
    IReadOnlyList<ExtraRowResponse> Extras,
    IReadOnlyList<ExtraLeaveTypeOptionResponse> LeaveTypeOptions)
{
    public static async Task<EmployeeAssignmentDetailResponse> FromAsync(EmployeeAssignmentDetail detail, IUserDirectory users, ILeaveTypeLookups lookups, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(detail);
        ArgumentNullException.ThrowIfNull(lookups);
        var classifications = (await lookups.GetLeaveClassificationsAsync(cancellationToken)).ToDictionary(c => c.Id);
        var names = await users.GetDisplayNamesAsync(
            detail.Assignments.SelectMany(a => new[] { a.CreatedBy, a.ModifiedBy })
                .Concat(detail.Extras.SelectMany(x => new[] { x.CreatedBy, x.ModifiedBy }))
                .OfType<int>().Distinct(),
            cancellationToken);
        var schemes = detail.Schemes.ToDictionary(s => s.Id);
        var types = detail.LeaveTypes.ToDictionary(t => t.Id);
        var linkSchemes = detail.Schemes.SelectMany(s => s.Links.Select(l => (l.Id, s.Description))).ToDictionary(x => x.Id, x => x.Description);
        var today = detail.Row.Evaluation.EvaluationDate ?? detail.Today;
        LookupItem? Classification(int typeId) => types.TryGetValue(typeId, out var type) ? classifications.GetValueOrDefault(type.LeaveClassificationId) : null;
        var employeeCos = detail.Row.Employee.ConditionOfServiceId;

        return new(
            EmployeeLeaveItem.From(detail.Row),
            [.. detail.Assignments.Select(a => new AssignmentRowResponse(
                a.Id,
                a.Version,
                a.AssignmentType,
                a.LeaveSchemeId,
                a.LeaveSchemeId is int id ? schemes.GetValueOrDefault(id)?.Description : null,
                a.StartDate,
                a.EndDate == ValueRules.OpenEndDate ? null : a.EndDate,
                a.Reason,
                a.Status,
                a.CreatedBy,
                names.GetValueOrDefault(a.CreatedBy),
                a.CreatedDate,
                a.ModifiedBy,
                a.ModifiedBy is int modifier ? names.GetValueOrDefault(modifier) : null,
                a.ModifiedDate))],
            [.. detail.Schemes
                .OrderBy(s => s.Description, StringComparer.OrdinalIgnoreCase)
                .Select(s => new AssignableSchemeResponse(
                    s.Id,
                    s.Description,
                    s.ConditionOfServiceId,
                    s.StartDate,
                    s.EndDate == ValueRules.OpenEndDate ? null : s.EndDate,
                    s.ConditionOfServiceId == employeeCos))],
            new ProcessingModeResponse(detail.Mode.IsV2, LeaveProcessingMode.KeyName, detail.Mode.StoredValue),
            detail.V2StartDate,
            detail.Today,
            detail.DirectChanges.Allowed,
            detail.DirectChanges.Message,
            [.. detail.SchemeLeaveTypes.Select(t => new SchemeLeaveTypeResponse(
                t.LeaveTypeId,
                t.Description,
                classifications.GetValueOrDefault(t.LeaveClassificationId)?.Abbreviation?.Trim(),
                classifications.GetValueOrDefault(t.LeaveClassificationId)?.Color?.Trim(),
                t.AppliesToEmployee))],
            [.. detail.Extras.Select(x => new ExtraRowResponse(
                x.Id,
                x.Version,
                x.LeaveTypeId,
                types.GetValueOrDefault(x.LeaveTypeId)?.Description ?? $"Leave Type {x.LeaveTypeId.ToString(CultureInfo.InvariantCulture)}",
                Classification(x.LeaveTypeId)?.Abbreviation?.Trim(),
                Classification(x.LeaveTypeId)?.Color?.Trim(),
                x.StartDate,
                x.EndDate == ValueRules.OpenEndDate ? null : x.EndDate,
                x.Reason,
                x.Status,
                x.SupersededBySchemeLinkId is int link ? linkSchemes.GetValueOrDefault(link) ?? "a scheme link that no longer exists" : null,
                x.SplitFromId,
                x.Status == AssignmentStatus.Active && x.Covers(today),
                x.CreatedBy,
                names.GetValueOrDefault(x.CreatedBy),
                x.CreatedDate,
                x.ModifiedBy,
                x.ModifiedBy is int modifier ? names.GetValueOrDefault(modifier) : null,
                x.ModifiedDate))],
            [.. detail.LeaveTypes
                .Where(t => t.EndDate >= detail.Today)
                .OrderBy(t => t.Description, StringComparer.OrdinalIgnoreCase)
                .Select(t => new ExtraLeaveTypeOptionResponse(
                    t.Id,
                    t.Description,
                    t.StartDate,
                    t.EndDate == ValueRules.OpenEndDate ? null : t.EndDate,
                    t.ApplicableGenderId is null || t.ApplicableGenderId == detail.GenderId,
                    classifications.GetValueOrDefault(t.LeaveClassificationId)?.Abbreviation?.Trim(),
                    classifications.GetValueOrDefault(t.LeaveClassificationId)?.Color?.Trim()))]);
    }
}

/// <param name="Color">The classification colour (Const_LeaveClassification_sys.Color), e.g. "#00BCD4".</param>
internal sealed record SchemeLeaveTypeResponse(int LeaveTypeId, string Description, string? Abbreviation, string? Color, bool AppliesToEmployee);

// JSON contracts of /api/leave/employee-schemes. Dates are yyyy-MM-dd; a null endDate means open-ended.

/// <param name="IsV2">True only when AAAA_ConfigSettings 'LeaveProcessingVersion' is 'V2'; otherwise processing is inactive.</param>
internal sealed record ProcessingModeResponse(bool IsV2, string KeyName, string? StoredValue);

internal sealed record ReasonResponse(string Code, string Message);

internal sealed record AssignmentResponse(
    int Id,
    AssignmentType AssignmentType,
    int? LeaveSchemeId,
    string? LeaveScheme,
    DateOnly StartDate,
    DateOnly? EndDate,
    string? Reason);

internal sealed record ExtraLeaveTypeResponse(
    int Id,
    int LeaveTypeId,
    string LeaveType,
    DateOnly StartDate,
    DateOnly? EndDate,
    string Reason,
    bool IsCurrent,
    IReadOnlyList<ReasonResponse> Issues);

/// <param name="EmployeeNumber">Employee_ID padded to eight digits, as EMS reports show it.</param>
/// <param name="EvaluationDate">The date the state describes (see EmployeeLeaveEvaluation).</param>
internal sealed record EmployeeLeaveItem(
    int Id,
    string EmployeeNumber,
    string? EmpCode,
    string FullName,
    EmploymentStatus EmploymentStatus,
    DateOnly? JoiningDate,
    DateOnly? EndDate,
    string? Gender,
    string? EmployeeType,
    string? EmployeeSubtype,
    int? ConditionOfServiceId,
    string? ConditionOfService,
    string? Shift,
    string? ShiftRotation,
    string? RotationWeek,
    IReadOnlyList<string> CommunicationMethods,
    string? EmailAddress,
    string? CellNumber,
    EmployeeLeaveState State,
    DateOnly? EvaluationDate,
    AssignmentResponse? CurrentAssignment,
    DateOnly? NextAssignmentStart,
    bool Paused,
    IReadOnlyList<ReasonResponse> Reasons,
    IReadOnlyList<string> Notes,
    IReadOnlyList<ExtraLeaveTypeResponse> ExtraLeaveTypes)
{
    public static EmployeeLeaveItem From(EmployeeLeaveRow row)
    {
        var e = row.Employee;
        var evaluation = row.Evaluation;
        var current = evaluation.CurrentAssignment;
        return new(
            e.Id,
            e.Id.ToString("D8", CultureInfo.InvariantCulture),
            e.EmpCode,
            e.FullName,
            evaluation.EmploymentStatus,
            e.JoiningDate,
            e.EndDate == ValueRules.OpenEndDate ? null : e.EndDate,
            e.Gender,
            e.EmployeeType,
            e.EmployeeSubtype,
            e.ConditionOfServiceId,
            e.ConditionOfService,
            e.Shift,
            e.ShiftRotation,
            e.RotationWeek,
            CommunicationMethodLabels.Of(e.Communication),
            e.EmailAddress,
            e.CellNumber,
            evaluation.State,
            evaluation.EvaluationDate,
            current is null ? null : new AssignmentResponse(
                current.Id,
                current.AssignmentType,
                current.LeaveSchemeId,
                row.CurrentScheme,
                current.StartDate,
                current.EndDate == ValueRules.OpenEndDate ? null : current.EndDate,
                current.Reason),
            evaluation.NextAssignment?.StartDate,
            evaluation.Paused,
            [.. evaluation.Reasons.Select(r => new ReasonResponse(r.Code, r.Message))],
            evaluation.Notes,
            [.. evaluation.Extras.Select(x => new ExtraLeaveTypeResponse(
                x.Extra.Id,
                x.Extra.LeaveTypeId,
                x.LeaveType,
                x.Extra.StartDate,
                x.Extra.EndDate == ValueRules.OpenEndDate ? null : x.Extra.EndDate,
                x.Extra.Reason,
                x.IsCurrent,
                [.. x.Issues.Select(i => new ReasonResponse(i.Code, i.Message))]))]);
    }
}

internal sealed record SchemeOptionResponse(int Id, string Description);

/// <param name="Today">The date the states are evaluated for.</param>
internal sealed record EmployeeLeaveOverviewResponse(
    ProcessingModeResponse Mode,
    DateOnly? V2StartDate,
    DateOnly Today,
    IReadOnlyList<EmployeeLeaveItem> Employees,
    IReadOnlyList<SchemeOptionResponse> Schemes)
{
    public static EmployeeLeaveOverviewResponse From(EmployeeLeaveOverview overview) => new(
        new ProcessingModeResponse(overview.Mode.IsV2, LeaveProcessingMode.KeyName, overview.Mode.StoredValue),
        overview.V2StartDate,
        overview.Today,
        [.. overview.Rows.Select(EmployeeLeaveItem.From)],
        [.. overview.Schemes.OrderBy(s => s.Description, StringComparer.OrdinalIgnoreCase).Select(s => new SchemeOptionResponse(s.Id, s.Description))]);
}

internal sealed record EmployeeLeaveCheckResponse(DateTime CheckedAt, EmployeeLeaveSummary Summary, EmployeeLeaveOverviewResponse Overview);
