using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveRequests;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>Leave Management › Leave Calendar (permission 3308): approved leave of all employees, roster and month views.</summary>
internal static class LeaveCalendarEndpoints
{
    public static IEndpointRouteBuilder MapLeaveCalendarEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/calendar").WithTags("Leave Calendar")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.LeaveCalendar));

        group.MapGet("/filters", async (LeaveRosterService roster, CancellationToken cancellationToken) =>
                TypedResults.Ok(await roster.GetFiltersAsync(cancellationToken)))
            .WithName("GetLeaveCalendarFilters");

        group.MapGet("", async Task<IResult> (
                DateOnly from,
                DateOnly to,
                int? departmentId,
                int? divisionId,
                int? leaveTypeId,
                string? search,
                bool? onlyWithLeave,
                LeaveRosterService roster,
                CancellationToken cancellationToken) =>
            {
                var result = await roster.GetAsync(
                    new RosterRequest(from, to, departmentId, divisionId, leaveTypeId, search, onlyWithLeave ?? false),
                    cancellationToken);
                return result.Status == OperationStatus.Succeeded
                    ? TypedResults.Ok(result.Value)
                    : LeaveCaptureEndpoints.Validation(result.Errors);
            })
            .WithName("GetLeaveCalendar");

        return endpoints;
    }
}
