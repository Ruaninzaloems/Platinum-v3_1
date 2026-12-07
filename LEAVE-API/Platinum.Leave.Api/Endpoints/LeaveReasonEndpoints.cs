using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Authorization;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveReasons;
using Platinum.Leave.Domain.Configuration.LeaveReasons;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Api.Endpoints;

internal static class LeaveReasonEndpoints
{
    public static IEndpointRouteBuilder MapLeaveReasonEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/reasons").WithTags("Reasons for Leave").RequireAuthorization(LeavePolicies.For(LeavePermissions.LeaveReasons));

        // Every reason, enabled or not; the page filters by search, Leave Type and status.
        group.MapGet("", async (LeaveReasonService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var reasons = await service.GetAllAsync(cancellationToken);
                var types = (await service.GetLeaveTypesAsync(cancellationToken)).ToDictionary(t => t.Id);
                var names = await users.GetDisplayNamesAsync(reasons.Select(r => r.ModifiedBy ?? r.CreatedBy).Distinct(), cancellationToken);
                var today = service.Today;
                return TypedResults.Ok(reasons
                    .Select(reason => LeaveReasonListItem.From(reason, types.GetValueOrDefault(reason.LeaveTypeId), names, today))
                    .OrderBy(item => item.LeaveType, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(item => item.Description, StringComparer.OrdinalIgnoreCase)
                    .ToList());
            })
            .WithName("ListLeaveReasons");

        group.MapGet("/leave-types", async (LeaveReasonService service, CancellationToken cancellationToken) =>
            {
                var today = service.Today;
                return TypedResults.Ok((await service.GetLeaveTypesAsync(cancellationToken))
                    .Select(type => new LeaveReasonTypeOption(
                        type.Id,
                        type.Description,
                        type.StartDate,
                        type.EndDate == ValueRules.OpenEndDate ? null : type.EndDate,
                        type.EndDate < today))
                    .ToList());
            })
            .WithName("GetLeaveReasonLeaveTypes");

        group.MapGet("/{id:int}", async Task<IResult> (int id, LeaveReasonService service, IUserDirectory users, CancellationToken cancellationToken) =>
                await service.GetAsync(id, cancellationToken) is { } reason
                    ? TypedResults.Ok(await LeaveReasonResponse.FromAsync(reason, service, users, cancellationToken))
                    : NotFound("The reason does not exist."))
            .WithName("GetLeaveReason");

        group.MapPost("", async Task<IResult> (LeaveReasonRequest request, LeaveReasonService service, IUserDirectory users, CancellationToken cancellationToken) =>
                await ToResultAsync(await service.CreateAsync(request.ToDetails(), cancellationToken), service, users, created: true, cancellationToken))
            .WithName("CreateLeaveReason");

        group.MapPut("/{id:int}", async Task<IResult> (int id, LeaveReasonRequest request, LeaveReasonService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (request.Version is not long version)
                {
                    return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The record version is missing. Reload the page and try again.");
                }

                return await ToResultAsync(await service.UpdateAsync(id, version, request.ToDetails(), cancellationToken), service, users, created: false, cancellationToken);
            })
            .WithName("UpdateLeaveReason");

        group.MapGet("/{id:int}/history", async Task<IResult> (int id, LeaveReasonService service, CancellationToken cancellationToken) =>
                await service.GetHistoryAsync(id, cancellationToken) is { } entries
                    ? TypedResults.Ok(entries)
                    : NotFound("The reason does not exist."))
            .WithName("GetLeaveReasonHistory");

        return endpoints;
    }

    private static async Task<IResult> ToResultAsync(
        OperationResult<LeaveReason> result,
        LeaveReasonService service,
        IUserDirectory users,
        bool created,
        CancellationToken cancellationToken)
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                var response = await LeaveReasonResponse.FromAsync(result.Value!, service, users, cancellationToken);
                return created
                    ? TypedResults.Created($"/api/leave/reasons/{response.Id.ToString(CultureInfo.InvariantCulture)}", response)
                    : TypedResults.Ok(response);
            case OperationStatus.Invalid:
                return TypedResults.ValidationProblem(result.Errors
                    .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
                    .ToDictionary(errors => errors.Key, errors => errors.Select(error => error.Message).ToArray()));
            case OperationStatus.Conflict:
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message);
            default:
                return NotFound(result.Message ?? "The reason does not exist.");
        }
    }

    private static ProblemHttpResult NotFound(string message) => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: message);
}

// JSON contracts of /api/leave/reasons. Dates are yyyy-MM-dd; a null endDate means open-ended.

/// <summary>Create/update values; <see cref="Version"/> is required for updates. The Leave Type cannot change on update.</summary>
internal sealed record LeaveReasonRequest(long? Version, int? LeaveTypeId, string? Description, bool? Enabled)
{
    public LeaveReasonDetails ToDetails() => new(LeaveTypeId, Description, Enabled ?? true);
}

/// <param name="Ended">The Leave Type ended before today; new reasons cannot be added to it.</param>
internal sealed record LeaveReasonTypeOption(int Id, string Description, DateOnly StartDate, DateOnly? EndDate, bool Ended);

internal sealed record LeaveReasonListItem(
    int Id,
    long Version,
    int LeaveTypeId,
    string LeaveType,
    bool LeaveTypeEnded,
    string Description,
    bool Enabled,
    DateTime LastChanged,
    int LastChangedBy,
    string? LastChangedByName)
{
    public static LeaveReasonListItem From(LeaveReason reason, LeaveTypeChoice? type, IReadOnlyDictionary<int, string> names, DateOnly today)
    {
        var lastBy = reason.ModifiedBy ?? reason.CreatedBy;
        return new(
            reason.Id,
            reason.Version,
            reason.LeaveTypeId,
            type?.Description ?? $"Leave Type {reason.LeaveTypeId.ToString(CultureInfo.InvariantCulture)}",
            type is not null && type.EndDate < today,
            reason.Description,
            reason.Enabled,
            reason.ModifiedDate ?? reason.CreatedDate,
            lastBy,
            names.GetValueOrDefault(lastBy));
    }
}

/// <param name="Today">Effective date the server records for changes made now.</param>
internal sealed record LeaveReasonResponse(
    int Id,
    long Version,
    int LeaveTypeId,
    string LeaveType,
    bool LeaveTypeEnded,
    string Description,
    bool Enabled,
    DateOnly Today,
    int CreatedBy,
    string? CreatedByName,
    DateTime CreatedDate,
    int? ModifiedBy,
    string? ModifiedByName,
    DateTime? ModifiedDate)
{
    public static async Task<LeaveReasonResponse> FromAsync(
        LeaveReason reason,
        LeaveReasonService service,
        IUserDirectory users,
        CancellationToken cancellationToken)
    {
        var today = service.Today;
        var type = (await service.GetLeaveTypesAsync(cancellationToken)).FirstOrDefault(t => t.Id == reason.LeaveTypeId);
        var names = await users.GetDisplayNamesAsync(new[] { reason.CreatedBy, reason.ModifiedBy }.OfType<int>(), cancellationToken);
        return new LeaveReasonResponse(
            reason.Id,
            reason.Version,
            reason.LeaveTypeId,
            type?.Description ?? $"Leave Type {reason.LeaveTypeId.ToString(CultureInfo.InvariantCulture)}",
            type is not null && type.EndDate < today,
            reason.Description,
            reason.Enabled,
            today,
            reason.CreatedBy,
            names.GetValueOrDefault(reason.CreatedBy),
            reason.CreatedDate,
            reason.ModifiedBy,
            reason.ModifiedBy is int modifier ? names.GetValueOrDefault(modifier) : null,
            reason.ModifiedDate);
    }
}
