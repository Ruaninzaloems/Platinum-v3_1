using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.ApprovalWorkflows;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.PositionApprovals;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.Configuration;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// /api/leave/approval-workflows (permission 3300, Leave Setup): the approval method of each transaction type and the
/// Configured Approval Workflows. Positions for the level pickers come from /api/leave/setup/positions.
/// </summary>
internal static class ApprovalWorkflowEndpoints
{
    public static IEndpointRouteBuilder MapApprovalWorkflowEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/approval-workflows")
            .WithTags("Approval Workflows")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.LeaveSetup))
            .AddEndpointFilter<ApprovalConfigurationChangedFilter>();

        group.MapGet("", async (ApprovalWorkflowService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(ApprovalOverviewResponse.From(await service.LoadAsync(cancellationToken))))
            .WithName("GetApprovalWorkflowOverview");

        group.MapPut("/setup/{type}", async Task<IResult> (
                ApprovalTransactionType type,
                ApprovalSetupRequest request,
                ApprovalWorkflowService service,
                CancellationToken cancellationToken) =>
            {
                var result = await service.SaveSetupAsync(type, request.Version, request.Method, request.OrganogramLevels, cancellationToken);
                return result.Status == OperationStatus.Succeeded
                    ? TypedResults.Ok(ApprovalSetupView.From(result.Value!))
                    : Problem(result);
            })
            .WithName("SaveApprovalSetup");

        group.MapGet("/{id:int}", async Task<IResult> (
                int id,
                ApprovalWorkflowService service,
                PositionApprovalService positions,
                IUserDirectory users,
                CancellationToken cancellationToken) =>
            {
                var snapshot = await service.LoadAsync(cancellationToken);
                var workflow = snapshot.Workflows.FirstOrDefault(w => w.Workflow.Id == id);
                return workflow is null
                    ? NotFound("The workflow does not exist.")
                    : TypedResults.Ok(await WorkflowDetailResponse.FromAsync(workflow, snapshot, positions, users, await service.CanChangeTransactionTypeAsync(workflow.Workflow, cancellationToken), cancellationToken));
            })
            .WithName("GetApprovalWorkflow");

        group.MapPost("", async Task<IResult> (WorkflowRequest request, ApprovalWorkflowService service, CancellationToken cancellationToken) =>
            {
                var result = await service.CreateWorkflowAsync(request.ToDetails(), cancellationToken);
                return result.Status == OperationStatus.Succeeded
                    ? TypedResults.Created($"/api/leave/approval-workflows/{result.Value!.Id}", new WorkflowSavedResponse(result.Value.Id, result.Value.Version))
                    : Problem(result);
            })
            .WithName("CreateApprovalWorkflow");

        group.MapPut("/{id:int}", async Task<IResult> (int id, WorkflowRequest request, ApprovalWorkflowService service, CancellationToken cancellationToken) =>
            {
                if (request.Version is not long version)
                {
                    return Validation("version", "The record version is missing. Reload the page and try again.");
                }

                return Saved(await service.UpdateWorkflowAsync(id, version, request.ToDetails(), cancellationToken));
            })
            .WithName("UpdateApprovalWorkflow");

        group.MapPost("/{id:int}/activate", async Task<IResult> (int id, VersionRequest request, ApprovalWorkflowService service, CancellationToken cancellationToken) =>
                Saved(await service.ActivateAsync(id, request.Version, cancellationToken)))
            .WithName("ActivateApprovalWorkflow");

        group.MapPost("/{id:int}/deactivate", async Task<IResult> (int id, VersionRequest request, ApprovalWorkflowService service, CancellationToken cancellationToken) =>
                Saved(await service.DeactivateAsync(id, request.Version, cancellationToken)))
            .WithName("DeactivateApprovalWorkflow");

        group.MapGet("/history", async (
                ApprovalTransactionType? transactionType,
                int? workflowId,
                ApprovalWorkflowService service,
                IUserDirectory users,
                CancellationToken cancellationToken) =>
            {
                var history = await service.GetHistoryAsync(transactionType, workflowId, cancellationToken);
                var names = await users.GetDisplayNamesAsync(history.Select(h => h.ChangedBy).Distinct(), cancellationToken);
                return TypedResults.Ok(history.Select(h => new ApprovalHistoryView(
                        h.Id, h.ChangeSetId, h.TransactionType, ApprovalTransactionTypes.Label(h.TransactionType), h.WorkflowId,
                        h.Field, h.PreviousValue, h.NewValue, h.ChangedBy, names.GetValueOrDefault(h.ChangedBy), h.ChangedDate))
                    .ToList());
            })
            .WithName("GetApprovalConfigHistory");

        group.MapGet("/employees", async (string? search, PositionApprovalService positions, CancellationToken cancellationToken) =>
                TypedResults.Ok((await positions.SearchEmployeesAsync(search, cancellationToken))
                    .Select(e => new ActingEmployeeOption(e.Id, e.EmpCode, e.FullName))
                    .ToList()))
            .WithName("SearchApprovalPreviewEmployees");

        group.MapGet("/preview", async Task<IResult> (
                ApprovalTransactionType transactionType,
                int employeeId,
                ApprovalWorkflowService service,
                PositionApprovalService positions,
                CancellationToken cancellationToken) =>
            {
                var result = await service.PreviewAsync(transactionType, employeeId, cancellationToken);
                if (result.Status != OperationStatus.Succeeded)
                {
                    return Problem(result);
                }

                var snapshot = await service.LoadAsync(cancellationToken);
                var holders = await positions.LoadAsync(cancellationToken);
                return TypedResults.Ok(ApprovalPreviewResponse.From(result.Value!, snapshot, holders));
            })
            .WithName("PreviewApprovalWorkflow");

        return endpoints;
    }

    private static IResult Saved(OperationResult<ApprovalWorkflow> result) =>
        result.Status == OperationStatus.Succeeded
            ? TypedResults.Ok(new WorkflowSavedResponse(result.Value!.Id, result.Value.Version))
            : Problem(result);

    private static IResult Problem<T>(OperationResult<T> result)
        where T : class => result.Status switch
        {
            OperationStatus.Invalid => TypedResults.ValidationProblem(result.Errors
                .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
                .ToDictionary(errors => errors.Key, errors => errors.Select(error => error.Message).ToArray())),
            OperationStatus.Conflict => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message),
            _ => NotFound(result.Message ?? "Not found."),
        };

    private static ValidationProblem Validation(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static ProblemHttpResult NotFound(string message) => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: message);
}

// ---- JSON contracts ----------------------------------------------------------------------------------------------

internal sealed record ApprovalSetupRequest(long? Version, ApprovalMethod? Method, byte? OrganogramLevels);

internal sealed record VersionRequest(long Version);

internal sealed record WorkflowLevelRequest(byte LevelNo, IReadOnlyList<int>? PositionIds);

/// <param name="Version">Required for updates.</param>
internal sealed record WorkflowRequest(
    long? Version,
    ApprovalTransactionType? TransactionType,
    string? Name,
    int? DepartmentId,
    int? DivisionId,
    IReadOnlyList<WorkflowLevelRequest>? Levels)
{
    public WorkflowDetails ToDetails() => new(
        TransactionType,
        Name,
        DepartmentId,
        DivisionId,
        [.. (Levels ?? []).Select(l => new WorkflowLevel(l.LevelNo, [.. (l.PositionIds ?? []).Distinct()]))]);
}

internal sealed record WorkflowSavedResponse(int Id, long Version);

internal sealed record ApprovalSetupView(ApprovalMethod Method, byte? OrganogramLevels, long Version, DateTime LastChanged)
{
    public static ApprovalSetupView From(ApprovalSetup setup) =>
        new(setup.Method, setup.OrganogramLevels, setup.Version, setup.ModifiedDate ?? setup.CreatedDate);
}

internal sealed record WorkflowReference(int Id, string Name);

internal sealed record TransactionTypeView(
    ApprovalTransactionType TransactionType,
    string Label,
    ApprovalSetupView? Setup,
    WorkflowReference? ActiveDefault,
    int WorkflowCount,
    int ActiveCount);

internal sealed record WorkflowListItem(
    int Id,
    long Version,
    ApprovalTransactionType TransactionType,
    string TransactionTypeLabel,
    string Name,
    int? DepartmentId,
    int? DivisionId,
    string Scope,
    bool IsActive,
    int LevelCount,
    int PositionCount,
    DateTime LastChanged);

internal sealed record ApprovalOverviewResponse(
    IReadOnlyList<TransactionTypeView> TransactionTypes,
    IReadOnlyList<WorkflowListItem> Workflows,
    IReadOnlyList<OrganisationOption> Departments,
    IReadOnlyList<OrganisationOption> Divisions)
{
    public static ApprovalOverviewResponse From(ApprovalConfigurationSnapshot snapshot) => new(
        [.. ApprovalTransactionTypes.All.Select(type =>
        {
            var ofType = snapshot.Workflows.Where(w => w.Workflow.TransactionType == type).ToList();
            var activeDefault = snapshot.ActiveDefault(type);
            return new TransactionTypeView(
                type,
                ApprovalTransactionTypes.Label(type),
                snapshot.Setups.TryGetValue(type, out var setup) ? ApprovalSetupView.From(setup) : null,
                activeDefault is null ? null : new WorkflowReference(activeDefault.Id, activeDefault.Name),
                ofType.Count,
                ofType.Count(w => w.Workflow.IsActive));
        })],
        [.. snapshot.Workflows
            .OrderBy(w => w.Workflow.TransactionType)
            .ThenBy(w => w.Workflow.Scope.IsDefault ? 0 : w.Workflow.Scope.IsDivision ? 2 : 1)
            .ThenBy(w => w.Workflow.Name, StringComparer.OrdinalIgnoreCase)
            .Select(w => new WorkflowListItem(
                w.Workflow.Id,
                w.Workflow.Version,
                w.Workflow.TransactionType,
                ApprovalTransactionTypes.Label(w.Workflow.TransactionType),
                w.Workflow.Name,
                w.Workflow.DepartmentId,
                w.Workflow.DivisionId,
                snapshot.ScopeText(w.Workflow.Scope),
                w.Workflow.IsActive,
                w.Levels.Count,
                w.Levels.Sum(l => l.PositionIds.Count),
                w.Workflow.ModifiedDate ?? w.Workflow.CreatedDate))],
        [.. snapshot.Departments.Values.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(OrganisationOption.From)],
        [.. snapshot.Divisions.Values.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(OrganisationOption.From)]);
}

/// <summary>A level position with who holds it today (an active acting employee replaces the incumbent).</summary>
internal sealed record LevelPositionView(int PositionId, string Description, bool IsActive, string? HolderName, bool HolderIsActing, bool IsVacant);

internal sealed record LevelView(byte LevelNo, IReadOnlyList<LevelPositionView> Positions);

internal sealed record WorkflowDetailResponse(
    int Id,
    long Version,
    ApprovalTransactionType TransactionType,
    string TransactionTypeLabel,
    string Name,
    int? DepartmentId,
    int? DivisionId,
    string Scope,
    bool IsActive,
    bool IsDefaultInUse,
    bool CanChangeTransactionType,
    IReadOnlyList<LevelView> Levels,
    int CreatedBy,
    string? CreatedByName,
    DateTime CreatedDate,
    int? ModifiedBy,
    string? ModifiedByName,
    DateTime? ModifiedDate)
{
    public static async Task<WorkflowDetailResponse> FromAsync(
        WorkflowWithLevels item,
        ApprovalConfigurationSnapshot snapshot,
        PositionApprovalService positions,
        IUserDirectory users,
        bool canChangeTransactionType,
        CancellationToken cancellationToken)
    {
        var holders = await positions.LoadAsync(cancellationToken);
        var w = item.Workflow;
        var names = await users.GetDisplayNamesAsync(new[] { w.CreatedBy, w.ModifiedBy }.OfType<int>(), cancellationToken);
        return new WorkflowDetailResponse(
            w.Id,
            w.Version,
            w.TransactionType,
            ApprovalTransactionTypes.Label(w.TransactionType),
            w.Name,
            w.DepartmentId,
            w.DivisionId,
            snapshot.ScopeText(w.Scope),
            w.IsActive,
            w.IsActive && w.Scope.IsDefault && snapshot.Setups.GetValueOrDefault(w.TransactionType)?.Method == ApprovalMethod.Configured,
            canChangeTransactionType,
            LevelViews(item.Levels, holders),
            w.CreatedBy,
            names.GetValueOrDefault(w.CreatedBy),
            w.CreatedDate,
            w.ModifiedBy,
            w.ModifiedBy is int modifier ? names.GetValueOrDefault(modifier) : null,
            w.ModifiedDate);
    }

    internal static IReadOnlyList<LevelView> LevelViews(IEnumerable<WorkflowLevel> levels, PositionApprovalSnapshot holders)
    {
        LevelPositionView Position(int id)
        {
            var holder = holders.HolderOf(id, holders.Today);
            return new LevelPositionView(
                id,
                holders.NameOf(id).Trim(),
                holders.Positions.GetValueOrDefault(id)?.IsActive ?? false,
                holder.EmployeeId is int employee ? holders.EmployeeNameOf(employee) : null,
                holder.IsActing,
                holder.EmployeeId is null);
        }

        return levels
            .OrderBy(l => l.LevelNo)
            .Select(l => new LevelView(
                l.LevelNo,
                l.PositionIds.Select(Position).OrderBy(p => p.Description, StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();
    }
}

internal sealed record ApprovalHistoryView(
    long Id,
    Guid ChangeSetId,
    ApprovalTransactionType TransactionType,
    string TransactionTypeLabel,
    int? WorkflowId,
    string Field,
    string? PreviousValue,
    string? NewValue,
    int ChangedBy,
    string? ChangedByName,
    DateTime ChangedDate);

internal sealed record ApprovalPreviewResponse(
    ApprovalTransactionType TransactionType,
    string TransactionTypeLabel,
    int EmployeeId,
    string EmployeeName,
    string? Position,
    string? Department,
    string? Division,
    ApprovalMethod? Method,
    byte? OrganogramLevels,
    WorkflowReference? Workflow,
    string? MatchedBy,
    IReadOnlyList<LevelView> Levels,
    string Message)
{
    public static ApprovalPreviewResponse From(ApprovalPreview preview, ApprovalConfigurationSnapshot snapshot, PositionApprovalSnapshot holders) => new(
        preview.TransactionType,
        ApprovalTransactionTypes.Label(preview.TransactionType),
        preview.Employee.Id,
        preview.Employee.FullName,
        preview.Position?.Description.Trim(),
        preview.Position is { } p ? snapshot.Departments.GetValueOrDefault(p.DepartmentId)?.Name : null,
        preview.Position?.DivisionId is int division ? snapshot.Divisions.GetValueOrDefault(division)?.Name : null,
        preview.Setup?.Method,
        preview.Setup?.OrganogramLevels,
        preview.Workflow is { } w ? new WorkflowReference(w.Workflow.Id, w.Workflow.Name) : null,
        preview.MatchedBy,
        preview.Workflow is { } chosen ? WorkflowDetailResponse.LevelViews(chosen.Levels, holders) : [],
        preview.Message);
}
