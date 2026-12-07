using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Authorization;
using System.Text.Json;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.PositionApprovals;
using Platinum.Leave.Domain.Configuration;

namespace Platinum.Leave.Api.Endpoints;

internal static class LeaveSetupEndpoints
{
    public static IEndpointRouteBuilder MapLeaveSetupEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/setup").WithTags("Leave Setup").RequireAuthorization(LeavePolicies.For(LeavePermissions.LeaveSetup))
            .AddEndpointFilter<ApprovalConfigurationChangedFilter>();

        group.MapGet("", async (LeaveSetupService service, PositionApprovalService positions, IUserDirectory users, CancellationToken cancellationToken) =>
                TypedResults.Ok(await LeaveSetupResponse.FromAsync(await service.GetAsync(cancellationToken), positions, users, cancellationToken)))
            .WithName("GetLeaveSetup");

        group.MapPut("", async Task<IResult> (
                LeaveSetupRequest request,
                LeaveSetupService service,
                PositionApprovalService positions,
                IUserDirectory users,
                CancellationToken cancellationToken) =>
            {
                var result = await service.SaveAsync(request.ToSettings(), request.MasterApproverPositionId, cancellationToken);
                if (result.Setup is null)
                {
                    return TypedResults.ValidationProblem(result.Errors
                        .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
                        .ToDictionary(errors => errors.Key, errors => errors.Select(error => error.Message).ToArray()));
                }

                // The Leave Permissions setting decides whether anyone holds 3312: re-read everyone's permissions.
                CachedUserPermissions.ForgetAll();
                return TypedResults.Ok(await LeaveSetupResponse.FromAsync(result.Setup, positions, users, cancellationToken));
            })
            .WithName("SaveLeaveSetup");

        // The Master Approver picker: enabled positions that are not obsolete, with who holds them today.
        group.MapGet("/positions", async (PositionApprovalService positions, CancellationToken cancellationToken) =>
            {
                var snapshot = await positions.LoadAsync(cancellationToken);
                return TypedResults.Ok(snapshot.Positions.Values
                    .Where(position => position.IsActive)
                    .OrderBy(position => position.Description, StringComparer.OrdinalIgnoreCase)
                    .Select(position => MasterApproverView.From(position.Id, snapshot))
                    .ToList());
            })
            .WithName("GetLeaveSetupPositions");

        group.MapGet("/master-approver/history", async (
                LeaveSetupService service,
                PositionApprovalService positions,
                IUserDirectory users,
                CancellationToken cancellationToken) =>
            {
                var history = await service.GetMasterApproverHistoryAsync(cancellationToken);
                var snapshot = await positions.LoadAsync(cancellationToken);
                var names = await users.GetDisplayNamesAsync(history.Select(h => h.ChangedBy).Distinct(), cancellationToken);
                return TypedResults.Ok(history.Select(h => new MasterApproverHistoryView(
                        h.Id,
                        h.PreviousPositionId,
                        h.PreviousPositionId is int previous ? snapshot.NameOf(previous) : null,
                        h.PositionId,
                        h.PositionId is int current ? snapshot.NameOf(current) : null,
                        h.ChangedBy,
                        names.GetValueOrDefault(h.ChangedBy),
                        h.ChangedDate))
                    .ToList());
            })
            .WithName("GetMasterApproverHistory");

        return endpoints;
    }
}

/// <param name="MasterApproverPositionId">The single Leave Master Approver position; null = none.</param>
internal sealed record LeaveSetupRequest(
    bool EnableLeave,
    DateOnly? LeaveStartDate,
    bool SendEmailNotifications,
    bool SendSmsNotifications,
    int? ApprovalReminderAfterDays,
    int EscalationDurationDays,
    int? NotificationForfeitLeaveDays,
    int PriorFinancialYearProcessingMonths,
    int? MasterApproverPositionId,
    bool AllowPermissionMaintenance = false,
    int? ApprovalReminderRepeatDays = null)
{
    public LeaveSetupSettings ToSettings() => new(
        EnableLeave,
        LeaveStartDate,
        SendEmailNotifications,
        SendSmsNotifications,
        ApprovalReminderAfterDays,
        EscalationDurationDays,
        NotificationForfeitLeaveDays,
        PriorFinancialYearProcessingMonths,
        AllowPermissionMaintenance,
        ApprovalReminderRepeatDays);
}

/// <summary>A position as the Master Approver picker shows it, with who holds its authority today.</summary>
internal sealed record MasterApproverView(
    int PositionId,
    string? Code,
    string Description,
    bool IsActive,
    int? HolderEmployeeId,
    string? HolderName,
    bool HolderIsActing,
    bool IsVacant)
{
    public static MasterApproverView From(int positionId, PositionApprovalSnapshot snapshot)
    {
        var position = snapshot.Positions.GetValueOrDefault(positionId);
        var holder = snapshot.HolderOf(positionId, snapshot.Today);
        return new MasterApproverView(
            positionId,
            position?.Code,
            snapshot.NameOf(positionId),
            position?.IsActive ?? false,
            holder.EmployeeId,
            holder.EmployeeId is int employee ? snapshot.EmployeeNameOf(employee) : null,
            holder.IsActing,
            holder.EmployeeId is null);
    }
}

internal sealed record MasterApproverHistoryView(
    long Id,
    int? PreviousPositionId,
    string? PreviousPosition,
    int? PositionId,
    string? Position,
    int ChangedBy,
    string? ChangedByName,
    DateTime ChangedDate);

/// <param name="IsConfigured">False until the setup has been saved once; the other values are then defaults.</param>
/// <param name="CreatedBy">User_UserDetail.User_ID; <paramref name="CreatedByName"/> is that user's name when found.</param>
/// <param name="MasterApprover">The Master Approver position with its holder today; null when none is configured.</param>
internal sealed record LeaveSetupResponse(
    bool IsConfigured,
    bool EnableLeave,
    DateOnly? LeaveStartDate,
    bool SendEmailNotifications,
    bool SendSmsNotifications,
    int? ApprovalReminderAfterDays,
    int? ApprovalReminderRepeatDays,
    int EscalationDurationDays,
    int? NotificationForfeitLeaveDays,
    int PriorFinancialYearProcessingMonths,
    bool AllowPermissionMaintenance,
    int? MasterApproverPositionId,
    MasterApproverView? MasterApprover,
    int? CreatedBy,
    string? CreatedByName,
    DateTime? CreatedDate,
    int? ModifiedBy,
    string? ModifiedByName,
    DateTime? ModifiedDate)
{
    public static async Task<LeaveSetupResponse> FromAsync(
        LeaveSetup? setup,
        PositionApprovalService positions,
        IUserDirectory users,
        CancellationToken cancellationToken)
    {
        var settings = setup?.Settings ?? LeaveSetupSettings.Default;

        var createdBy = setup?.CreatedBy;
        var modifiedBy = setup?.ModifiedBy;

        var userIds = new[] { createdBy, modifiedBy }.OfType<int>();
        var names = await users.GetDisplayNamesAsync(userIds, cancellationToken);
        string? NameOf(int? userId) => userId is int id && names.TryGetValue(id, out var name) ? name : null;

        MasterApproverView? master = null;
        if (setup?.MasterApproverPositionId is int masterId)
        {
            master = MasterApproverView.From(masterId, await positions.LoadAsync(cancellationToken));
        }

        return new LeaveSetupResponse(
            setup is not null,
            settings.EnableLeave,
            settings.LeaveStartDate,
            settings.SendEmailNotifications,
            settings.SendSmsNotifications,
            settings.ApprovalReminderAfterDays,
            settings.ApprovalReminderRepeatDays,
            settings.EscalationDurationDays,
            settings.NotificationForfeitLeaveDays,
            settings.PriorFinancialYearProcessingMonths,
            settings.AllowPermissionMaintenance,
            setup?.MasterApproverPositionId,
            master,
            createdBy,
            NameOf(createdBy),
            setup?.CreatedDate,
            modifiedBy,
            NameOf(modifiedBy),
            setup?.ModifiedDate);
    }
}
