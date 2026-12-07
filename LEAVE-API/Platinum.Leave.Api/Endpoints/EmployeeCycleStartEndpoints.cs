using System.Text.Json;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// Leave Management › Employee Leave Schemes › Cycle start dates (employment change design §6). Every write answers
/// with the refreshed list, so the page shows the new lock state.
/// </summary>
internal static class EmployeeCycleStartEndpoints
{
    public static IEndpointRouteBuilder MapEmployeeCycleStartEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/employee-schemes/{employeeId:int}/cycle-starts")
            .WithTags("Employee Leave Schemes")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.EmployeeSchemes));

        group.MapGet("", async Task<IResult> (int employeeId, EmployeeCycleStartService service, IUserDirectory users, CancellationToken cancellationToken) =>
            await service.GetAsync(employeeId, cancellationToken) is { } view
                ? TypedResults.Ok(await CycleStartsResponse.FromAsync(view, users, cancellationToken))
                : TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "The employee does not exist."));

        group.MapPost("", async Task<IResult> (int employeeId, CycleStartRequest request, EmployeeCycleStartService service, IUserDirectory users, CancellationToken cancellationToken) =>
            await ToResultAsync(await service.CreateAsync(employeeId, request.ToDetails(), cancellationToken), employeeId, service, users, cancellationToken));

        group.MapPut("/{id:int}", async Task<IResult> (int employeeId, int id, CycleStartRequest request, EmployeeCycleStartService service, IUserDirectory users, CancellationToken cancellationToken) =>
            request.Version is not long version
                ? BadRequest()
                : await ToResultAsync(await service.CorrectAsync(employeeId, id, version, request.ToDetails(), request.ChangeReason, cancellationToken),
                    employeeId, service, users, cancellationToken));

        group.MapPost("/{id:int}/cancel", async Task<IResult> (int employeeId, int id, CancelAssignmentRequest request, EmployeeCycleStartService service, IUserDirectory users, CancellationToken cancellationToken) =>
            request.Version is not long version
                ? BadRequest()
                : await ToResultAsync(await service.CancelAsync(employeeId, id, version, request.ChangeReason, cancellationToken),
                    employeeId, service, users, cancellationToken));

        return endpoints;
    }

    private static async Task<IResult> ToResultAsync(
        OperationResult<EmployeeCycleStart> result,
        int employeeId,
        EmployeeCycleStartService service,
        IUserDirectory users,
        CancellationToken cancellationToken)
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                var view = await service.GetAsync(employeeId, cancellationToken);
                return TypedResults.Ok(await CycleStartsResponse.FromAsync(view!, users, cancellationToken));
            case OperationStatus.Invalid:
                return TypedResults.ValidationProblem(result.Errors
                    .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
                    .ToDictionary(errors => errors.Key, errors => errors.Select(error => error.Message).ToArray()));
            case OperationStatus.Conflict:
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message);
            default:
                return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: result.Message ?? "The record does not exist.");
        }
    }

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult BadRequest() =>
        TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The record version is missing. Reload the employee and try again.");
}

/// <summary>Add or correct a cycle start date; version and changeReason are for corrections.</summary>
internal sealed record CycleStartRequest(int? LeaveTypeId, DateOnly? StartDate, string? Reason, long? Version = null, string? ChangeReason = null)
{
    public CycleStartDetails ToDetails() => new(LeaveTypeId, StartDate, Reason);
}

internal sealed record CycleStartRowResponse(
    int Id,
    int LeaveTypeId,
    string LeaveType,
    DateOnly StartDate,
    string Source,
    string Reason,
    string Status,
    string? LockedReason,
    long Version,
    string? CreatedBy,
    DateTime CreatedDate,
    string? ModifiedBy,
    DateTime? ModifiedDate);

internal sealed record CycleStartOptionResponse(int LeaveTypeId, string Description, int CycleLengthMonths, DateOnly? PostedUntil);

internal sealed record CycleStartHistoryResponse(
    long Id,
    int CycleStartId,
    string ChangeType,
    string LeaveType,
    DateOnly StartDate,
    string Reason,
    string Status,
    string? ChangeReason,
    string? ChangedBy,
    DateTime ChangedDate);

internal sealed record CycleStartsResponse(
    int EmployeeId,
    DateOnly? JoiningDate,
    IReadOnlyList<CycleStartRowResponse> Rows,
    IReadOnlyList<CycleStartOptionResponse> Options,
    IReadOnlyList<CycleStartHistoryResponse> History)
{
    public static async Task<CycleStartsResponse> FromAsync(EmployeeCycleStartView view, IUserDirectory users, CancellationToken cancellationToken)
    {
        var names = await users.GetDisplayNamesAsync(
            view.Rows.SelectMany(r => new[] { (int?)r.Row.CreatedBy, r.Row.ModifiedBy })
                .Concat(view.History.Select(h => (int?)h.ChangedBy))
                .OfType<int>().Distinct(),
            cancellationToken);
        var typeNames = view.Rows.ToDictionary(r => r.Row.Id, r => r.LeaveType);
        string? User(int? id) => id is int value ? names.GetValueOrDefault(value) ?? $"User {value}" : null;

        return new CycleStartsResponse(
            view.EmployeeId,
            view.JoiningDate,
            [.. view.Rows.Select(r => new CycleStartRowResponse(
                r.Row.Id, r.Row.LeaveTypeId, r.LeaveType, r.Row.StartDate, Source(r.Row.Source), r.Row.Reason, Status(r.Row.Status),
                r.LockedReason, r.Row.Version, User(r.Row.CreatedBy), r.Row.CreatedDate, User(r.Row.ModifiedBy), r.Row.ModifiedDate))],
            [.. view.Options.Select(o => new CycleStartOptionResponse(o.LeaveTypeId, o.Description, o.CycleLengthMonths, o.PostedUntil))],
            [.. view.History.OrderByDescending(h => h.ChangedDate).ThenByDescending(h => h.Id).Select(h => new CycleStartHistoryResponse(
                h.Id, h.EmployeeCycleStartId, h.ChangeType.ToString(), typeNames.GetValueOrDefault(h.EmployeeCycleStartId) ?? string.Empty,
                h.StartDate, h.Reason, Status(h.Status), h.ChangeReason, User(h.ChangedBy), h.ChangedDate))]);
    }

    private static string Source(CycleStartSource source) => source switch
    {
        CycleStartSource.SchemeChange => "Scheme change",
        CycleStartSource.AdditionalLeaveType => "Additional Leave Type",
        _ => "Manual",
    };

    private static string Status(AssignmentStatus status) => status == AssignmentStatus.Active ? "Active" : "Cancelled";
}
