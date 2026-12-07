using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Accruals;
using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Application.Workspace;
using Platinum.Leave.Domain.ApprovalWorkflows;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// /api/leave/workspace (phase 4): the Leave Dashboard, the approvals inbox, the team view, the user's own transactions
/// and the read-only transaction detail with its workflow history. Every signed-in user may call these; what each
/// returns is decided per transaction by <see cref="WorkspaceService"/> (own, approver, HR, Master Approver, manager,
/// Leave Setup). A transaction the user may not see answers 404, exactly like one that does not exist.
/// </summary>
internal static class WorkspaceEndpoints
{
    public static IEndpointRouteBuilder MapWorkspaceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/workspace").WithTags("Leave Workspace");

        group.MapGet("/dashboard", async (WorkspaceService workspace, ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken) =>
                TypedResults.Ok(await workspace.GetDashboardAsync(await permissions.GetAsync(user.UserId, cancellationToken), cancellationToken)))
            .WithName("GetLeaveDashboard");

        // The forfeit notification (Leave Setup "Notification Forfeit Leave"): the signed-in employee's leave at risk.
        group.MapGet("/forfeit-warnings", async (CycleEndService cycleEnds, IUserEmployeeLink employees, ICurrentUser user, CancellationToken cancellationToken) =>
                TypedResults.Ok(await employees.GetEmployeeIdAsync(user.UserId, cancellationToken) is int employeeId
                    ? await cycleEnds.GetUpcomingForfeitsAsync(employeeId, cancellationToken)
                    : []))
            .WithName("GetForfeitWarnings");

        group.MapGet("/inbox", async (WorkspaceService workspace, ApprovalRetryTrigger retry, ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken) =>
            {
                await retry.RunIfDueAsync(cancellationToken);
                return TypedResults.Ok(await workspace.GetInboxAsync(await permissions.GetAsync(user.UserId, cancellationToken), cancellationToken));
            })
            .WithName("GetApprovalInbox");

        group.MapGet("/my-transactions", async (WorkspaceService workspace, ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken) =>
                TypedResults.Ok(await workspace.GetMyTransactionsAsync(await permissions.GetAsync(user.UserId, cancellationToken), cancellationToken)))
            .WithName("GetMyLeaveTransactions");

        group.MapGet("/team", async (WorkspaceService workspace, ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken) =>
                TypedResults.Ok(await workspace.GetTeamAsync(await permissions.GetAsync(user.UserId, cancellationToken), cancellationToken)))
            .WithName("GetMyTeamLeave");

        group.MapGet("/batches", async (WorkspaceService workspace, ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken) =>
                TypedResults.Ok(await workspace.GetBatchesAsync(await permissions.GetAsync(user.UserId, cancellationToken), cancellationToken)))
            .WithName("GetBulkUploadBatches");

        group.MapGet("/transactions/{type}/{id:int}", async Task<IResult> (
                ApprovalTransactionType type,
                int id,
                WorkspaceService workspace,
                ICurrentUser user,
                CachedUserPermissions permissions,
                CancellationToken cancellationToken) =>
            {
                if (!ApprovalTransactionTypes.IsDefined(type))
                {
                    return NotFound();
                }

                var detail = await workspace.GetTransactionAsync(type, id, await permissions.GetAsync(user.UserId, cancellationToken), cancellationToken);
                return detail is null ? NotFound() : TypedResults.Ok(detail);
            })
            .WithName("GetLeaveTransaction");

        group.MapGet("/transactions/{type}/{id:int}/documents/{documentId:int}/content", async Task<IResult> (
                ApprovalTransactionType type,
                int id,
                int documentId,
                WorkspaceService workspace,
                ICurrentUser user,
                CachedUserPermissions permissions,
                CancellationToken cancellationToken) =>
            {
                if (!ApprovalTransactionTypes.IsDefined(type))
                {
                    return NotFound();
                }

                var content = await workspace.OpenDocumentAsync(type, id, documentId, await permissions.GetAsync(user.UserId, cancellationToken), cancellationToken);
                return content is null
                    ? NotFound()
                    : TypedResults.Stream(content.Content, content.Document.ContentType, content.Document.OriginalFileName);
            })
            .WithName("GetLeaveTransactionDocument");

        return endpoints;
    }

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult NotFound() =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "The transaction does not exist or you may not see it.");
}
