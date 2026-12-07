using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Workspace;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.ApprovalWorkflows;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// /api/leave/approvals: the approval routing engine (phase 3). Approval rights come from POSITIONS, not permissions:
/// any signed-in user may call these, and the engine checks that they hold a position of the current level (or the
/// Leave Master Approver position) today. Transactions are submitted from their own pages (capture, self-service,
/// adjustments); ApprovalProcessing:SubmissionEnabled switches processing on.
/// </summary>
internal static class ApprovalEndpoints
{
    public static IEndpointRouteBuilder MapApprovalEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/approvals").WithTags("Approvals");

        group.MapGet("/queue", async (ApprovalEngine engine, ApprovalRetryTrigger retry, CancellationToken cancellationToken) =>
            {
                await retry.RunIfDueAsync(cancellationToken);
                return TypedResults.Ok((await engine.GetQueueAsync(cancellationToken)).Select(QueueItemResponse.From).ToList());
            })
            .WithName("GetApprovalQueue");

        group.MapGet("/exceptions", async Task<IResult> (
                ApprovalEngine engine,
                ApprovalRetryTrigger retry,
                ICurrentUser user,
                CachedUserPermissions permissions,
                CancellationToken cancellationToken) =>
            {
                if (!await MayManageAsync(engine, user, permissions, cancellationToken))
                {
                    return Forbidden("Only Leave Setup users and the Leave Master Approver can see approval exceptions.");
                }

                await retry.RunIfDueAsync(cancellationToken);
                return TypedResults.Ok((await engine.GetExceptionsAsync(cancellationToken)).Select(ExceptionItemResponse.From).ToList());
            })
            .WithName("GetApprovalExceptions");

        group.MapPost("/retry", async Task<IResult> (
                ApprovalEngine engine,
                ApprovalRetryTrigger retry,
                ICurrentUser user,
                CachedUserPermissions permissions,
                CancellationToken cancellationToken) =>
            {
                if (!await MayManageAsync(engine, user, permissions, cancellationToken))
                {
                    return Forbidden("Only Leave Setup users and the Leave Master Approver can retry approval routing.");
                }

                return TypedResults.Ok(new RetryResponse(await retry.RunNowAsync(cancellationToken)));
            })
            .WithName("RetryApprovalRouting");

        // Phase 4: the same access rules as the transaction detail (own, approver, HR, Master Approver, manager, Leave Setup).
        group.MapGet("/history/{type}/{id:int}", async Task<IResult> (
                ApprovalTransactionType type,
                int id,
                ApprovalEngine engine,
                WorkspaceService workspace,
                ICurrentUser user,
                CachedUserPermissions permissions,
                CancellationToken cancellationToken) =>
            {
                if (!ApprovalTransactionTypes.IsDefined(type))
                {
                    return NotFound("Unknown transaction type.");
                }

                var subject = new ApprovalSubjectRef(type, id);
                var access = await workspace.AccessAsync(subject, await permissions.GetAsync(user.UserId, cancellationToken), cancellationToken);
                return access.Level == TransactionAccessLevel.None
                    ? NotFound("The transaction does not exist or you may not see it.")
                    : TypedResults.Ok(HistoryResponse.From(await engine.GetHistoryAsync(subject, cancellationToken)));
            })
            .WithName("GetApprovalHistory");

        group.MapPost("/{instanceId:int}/approve", async Task<IResult> (int instanceId, ApprovalActionRequest request, ApprovalEngine engine, CancellationToken cancellationToken) =>
                ToResult(await engine.ApproveAsync(instanceId, request.Version, request.Comment, cancellationToken)))
            .WithName("ApproveLevel");

        group.MapPost("/{instanceId:int}/decline", async Task<IResult> (int instanceId, ApprovalActionRequest request, ApprovalEngine engine, CancellationToken cancellationToken) =>
                ToResult(await engine.DeclineAsync(instanceId, request.Version, request.Comment, cancellationToken)))
            .WithName("DeclineLevel");

        group.MapPost("/{instanceId:int}/override/approve", async Task<IResult> (int instanceId, ApprovalActionRequest request, ApprovalEngine engine, CancellationToken cancellationToken) =>
                ToResult(await engine.OverrideApproveAsync(instanceId, request.Version, request.Comment, cancellationToken)))
            .WithName("OverrideApprove");

        group.MapPost("/{instanceId:int}/override/decline", async Task<IResult> (int instanceId, ApprovalActionRequest request, ApprovalEngine engine, CancellationToken cancellationToken) =>
                ToResult(await engine.OverrideDeclineAsync(instanceId, request.Version, request.Comment, cancellationToken)))
            .WithName("OverrideDecline");

        // Only the person who captured the transaction (or uploaded the batch), until a level is approved.
        group.MapPost("/{instanceId:int}/cancel", async Task<IResult> (int instanceId, ApprovalActionRequest request, ApprovalEngine engine, CancellationToken cancellationToken) =>
                ToResult(await engine.CancelAsync(instanceId, request.Version, request.Comment, cancellationToken)))
            .WithName("CancelPendingTransaction");

        // Approved leave that has not started: only its final approver or the Leave Master Approver (the engine checks
        // the positions); its ledger entries are reversed.
        group.MapPost("/transactions/{type}/{id:int}/cancel-approved", async Task<IResult> (
                ApprovalTransactionType type,
                int id,
                CancelApprovedRequest request,
                ApprovalEngine engine,
                CancellationToken cancellationToken) =>
                ApprovalTransactionTypes.IsDefined(type)
                    ? ToResult(await engine.CancelApprovedAsync(new ApprovalSubjectRef(type, id), request.Reason, cancellationToken))
                    : NotFound("The transaction does not exist."))
            .WithName("CancelApprovedTransaction");

        return endpoints;
    }

    private static async Task<bool> MayManageAsync(ApprovalEngine engine, ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken) =>
        (await permissions.GetAsync(user.UserId, cancellationToken)).Contains(LeavePermissions.LeaveSetup)
        || await engine.IsMasterApproverAsync(cancellationToken);

    private static IResult ToResult(OperationResult<ApprovalInstance> result) => result.Status switch
    {
        OperationStatus.Succeeded => TypedResults.Ok(InstanceResponse.From(result.Value!)),
        OperationStatus.Invalid => TypedResults.ValidationProblem(result.Errors
            .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
            .ToDictionary(errors => errors.Key, errors => errors.Select(error => error.Message).ToArray())),
        OperationStatus.Conflict => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message),
        OperationStatus.Forbidden => Forbidden(result.Message ?? "Not allowed."),
        _ => NotFound(result.Message ?? "Not found."),
    };

    private static ProblemHttpResult Forbidden(string message) => TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: message);

    private static ProblemHttpResult NotFound(string message) => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: message);
}

/// <summary>
/// After a successful change to Leave approval configuration (Leave Setup, Position Approval Setup, Approval
/// Workflows), retries the unresolved approval steps with the new configuration. A failing retry never fails the save.
/// </summary>
internal sealed partial class ApprovalConfigurationChangedFilter(ApprovalRetryTrigger retry, ILogger<ApprovalConfigurationChangedFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var result = await next(context);
        if (HttpMethods.IsGet(context.HttpContext.Request.Method)
            || result is not IStatusCodeHttpResult { StatusCode: >= 200 and < 300 })
        {
            return result;
        }

        try
        {
            await retry.RunNowAsync(context.HttpContext.RequestAborted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogRetryFailed(logger, exception);
        }

        return result;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retrying unresolved approval steps after a configuration change failed; the next check will retry.")]
    private static partial void LogRetryFailed(ILogger logger, Exception exception);
}


// ---- JSON contracts ----------------------------------------------------------------------------------------------

/// <param name="Comment">Approval comment (optional), decline / cancellation reason (required), override reason (optional).</param>
internal sealed record ApprovalActionRequest(int Version, string? Comment);

internal sealed record CancelApprovedRequest(string? Reason);

internal sealed record RetryResponse(int Changed);

internal sealed record QueueItemResponse(
    int InstanceId,
    int Version,
    ApprovalTransactionType TransactionType,
    int TransactionId,
    string DocumentNumber,
    int? EmployeeId,
    byte LevelNo,
    byte LevelCount,
    ApprovalStepStatus StepStatus,
    int? ViaPositionId,
    bool ViaActing,
    bool MayOverride,
    DateTime SubmittedDate)
{
    public static QueueItemResponse From(ApprovalQueueItem item) => new(
        item.InstanceId, item.Version, item.Subject.TransactionType, item.Subject.Id, item.Subject.DocumentNumber, item.EmployeeId,
        item.LevelNo, item.LevelCount, item.StepStatus, item.ViaPositionId, item.ViaActing, item.MayOverride, item.SubmittedDate);
}

internal sealed record ExceptionItemResponse(
    int InstanceId,
    int Version,
    ApprovalTransactionType TransactionType,
    int TransactionId,
    string DocumentNumber,
    int? EmployeeId,
    byte LevelNo,
    ApprovalExceptionKind Kind,
    RoutingExceptionCode? Code,
    IReadOnlyList<int> PositionIds,
    string Message,
    DateTime SubmittedDate)
{
    public static ExceptionItemResponse From(ApprovalExceptionItem item) => new(
        item.InstanceId, item.Version, item.Subject.TransactionType, item.Subject.Id, item.Subject.DocumentNumber, item.EmployeeId,
        item.LevelNo, item.Kind, item.Code, item.PositionIds, item.Message, item.SubmittedDate);
}

internal sealed record StepPositionResponse(int PositionId, string Description, bool AssignedByRetry);

internal sealed record StepResponse(
    byte LevelNo,
    ApprovalStepRole RequiredRole,
    ApprovalStepStatus Status,
    RoutingExceptionCode? ExceptionCode,
    string? ExceptionMessage,
    DateTime? ActivatedDate,
    DateTime? ClosedDate,
    int? ActionedByUserId,
    int? ActionedByEmployeeId,
    int? ActionedViaPositionId,
    bool? ActionedAsActing,
    string? Comment,
    IReadOnlyList<StepPositionResponse> Positions)
{
    public static StepResponse From(ApprovalStep step) => new(
        step.LevelNo, step.RequiredRole, step.Status, step.ExceptionCode, step.ExceptionMessage, step.ActivatedDate, step.ClosedDate,
        step.ActionedByUserId, step.ActionedByEmployeeId, step.ActionedViaPositionId, step.ActionedAsActing, step.Comment,
        [.. step.Positions.OrderBy(p => p.PositionId).Select(p => new StepPositionResponse(p.PositionId, p.PositionDescription, p.AssignedByRetry))]);
}

internal sealed record InstanceResponse(
    int Id,
    int Version,
    ApprovalTransactionType TransactionType,
    int TransactionId,
    string DocumentNumber,
    short RoundNo,
    ApprovalMethod Method,
    byte? OrganogramLevels,
    int? WorkflowId,
    string? WorkflowName,
    int? WorkflowVersion,
    WorkflowMatch? WorkflowMatch,
    ApprovalInstanceStatus Status,
    ApprovalOutcome? Outcome,
    byte? CurrentLevelNo,
    byte LevelCount,
    DateTime SubmittedDate,
    int? CompletedBy,
    DateTime? CompletedDate,
    IReadOnlyList<StepResponse> Steps)
{
    public static InstanceResponse From(ApprovalInstance instance) => new(
        instance.Id, instance.Version, instance.TransactionType, instance.Subject.Id, instance.Subject.DocumentNumber, instance.RoundNo,
        instance.Method, instance.OrganogramLevels, instance.WorkflowId, instance.WorkflowName, instance.WorkflowVersion, instance.WorkflowMatch,
        instance.Status, instance.Outcome, instance.CurrentLevelNo, instance.LevelCount, instance.SubmittedDate, instance.CompletedBy,
        instance.CompletedDate, [.. instance.Steps.OrderBy(s => s.LevelNo).Select(StepResponse.From)]);
}

internal sealed record EventResponse(
    long Id,
    int InstanceId,
    byte? LevelNo,
    ApprovalEventType EventType,
    int? ActorUserId,
    int? ActorEmployeeId,
    int? ActorPositionId,
    bool? ActorIsActing,
    bool IsMasterApprover,
    string? PositionIds,
    string? Detail,
    string? Comment,
    DateTime OccurredAt)
{
    public static EventResponse From(ApprovalEvent e) => new(
        e.Id, e.InstanceId, e.LevelNo, e.EventType, e.ActorUserId, e.ActorEmployeeId, e.ActorPositionId, e.ActorIsActing,
        e.IsMasterApprover, e.PositionIds, e.Detail, e.Comment, e.OccurredAt);
}

internal sealed record HistoryResponse(IReadOnlyList<InstanceResponse> Rounds, IReadOnlyList<EventResponse> Events)
{
    public static HistoryResponse From(ApprovalHistory history) =>
        new([.. history.Rounds.Select(InstanceResponse.From)], [.. history.Events.Select(EventResponse.From)]);
}
