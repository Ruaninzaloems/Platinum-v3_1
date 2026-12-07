using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Application.LeaveAdjustments;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// Leave Management › Leave Adjustments: /api/leave/adjustments (Platinum Leave - Leave Adjustments). Opening Balances
/// additionally need Capture Opening Balances. Every type is saved as a draft (documents attached), then submitted for
/// approval; it changes the balance once finally approved.
/// </summary>
internal static class LeaveAdjustmentEndpoints
{
    private const string BasePath = "/api/leave/adjustments";

    public static IEndpointRouteBuilder MapLeaveAdjustmentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(BasePath).WithTags("Leave Adjustments")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.LeaveAdjustments));

        group.MapGet("/employees", async (string? search, IEmployeeLeaveDataReader employees, CancellationToken cancellationToken) =>
                TypedResults.Ok(LeaveCaptureEndpoints.SearchEmployees((await employees.LoadAsync(cancellationToken)).Employees, search)))
            .WithName("SearchAdjustmentEmployees");

        group.MapGet("/employees/{employeeId:int}/context", async Task<IResult> (int employeeId, LeaveCaptureService service, ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken) =>
            {
                var result = await service.GetContextAsync(employeeId, cancellationToken);
                if (result.Status != OperationStatus.Succeeded)
                {
                    return ToResult(result, context => context);
                }

                return TypedResults.Ok(new AdjustmentContextResponse(result.Value!, await MayCaptureOpeningBalancesAsync(user, permissions, cancellationToken)));
            })
            .WithName("GetAdjustmentContext");

        group.MapPost("/employees/{employeeId:int}/preview", async Task<IResult> (int employeeId, LeaveAdjustmentInput input, LeaveAdjustmentService service, CancellationToken cancellationToken) =>
                ToResult(await service.PreviewAsync(employeeId, input.ToDetails(), input.AdjustmentId, cancellationToken), AdjustmentPreviewResponse.From))
            .WithName("PreviewLeaveAdjustment");

        group.MapGet("/", async (int? employeeId, LeaveAdjustmentService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.SearchAsync(employeeId, cancellationToken)))
            .WithName("SearchLeaveAdjustments");

        group.MapPost("/", async Task<IResult> (NewLeaveAdjustmentInput input, LeaveAdjustmentService service, LeaveSubmissionService submission, ICurrentUser user, CachedUserPermissions permissions, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (input.EmployeeId is not int employeeId)
                {
                    return LeaveCaptureEndpoints.Validation([new FieldError("EmployeeId", "Employee is required.")]);
                }

                var mayCaptureOpeningBalances = await MayCaptureOpeningBalancesAsync(user, permissions, cancellationToken);
                return await SavedAsync(await service.CreateAsync(employeeId, input.ToDetails(), mayCaptureOpeningBalances, cancellationToken), users, submission, created: true, cancellationToken);
            })
            .WithName("CreateLeaveAdjustment");

        group.MapGet("/{id:int}", async Task<IResult> (int id, LeaveAdjustmentService service, LeaveSubmissionService submission, IUserDirectory users, CancellationToken cancellationToken) =>
                await service.GetAsync(id, cancellationToken) is { } adjustment
                    ? TypedResults.Ok(await ResponseAsync(adjustment, users, submission, cancellationToken))
                    : NotFound("The adjustment does not exist."))
            .WithName("GetLeaveAdjustment");

        // A draft, or a submitted adjustment before its first approval (it is then resubmitted: a new approval round).
        group.MapPut("/{id:int}", async Task<IResult> (int id, LeaveAdjustmentInput input, LeaveSubmissionService submission, ICurrentUser user, CachedUserPermissions permissions, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (input.Version is not long version)
                {
                    return MissingVersion();
                }

                var mayCaptureOpeningBalances = await MayCaptureOpeningBalancesAsync(user, permissions, cancellationToken);
                return await SavedAsync(await submission.UpdateAdjustmentAsync(id, version, input.ToDetails(), mayCaptureOpeningBalances, cancellationToken), users, submission, created: false, cancellationToken);
            })
            .WithName("UpdateLeaveAdjustment");

        // Submits a draft for approval (an Opening Balance also needs Capture Opening Balances); it changes the balance
        // once finally approved.
        group.MapPost("/{id:int}/submit", async Task<IResult> (int id, SubmitTransactionInput input, LeaveSubmissionService submission, ICurrentUser user, CachedUserPermissions permissions, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (input.Version is not long version)
                {
                    return MissingVersion();
                }

                var mayCaptureOpeningBalances = await MayCaptureOpeningBalancesAsync(user, permissions, cancellationToken);
                return await SavedAsync(await submission.SubmitAdjustmentAsync(id, version, mayCaptureOpeningBalances, cancellationToken), users, submission, created: false, cancellationToken);
            })
            .WithName("SubmitLeaveAdjustment");

        // A draft (its capturer), or a pending adjustment (through its approval run). Approved ones are never cancelled.
        group.MapPost("/{id:int}/cancel", async Task<IResult> (int id, CancelLeaveRequestInput input, LeaveSubmissionService submission, ICurrentUser user, CachedUserPermissions permissions, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (input.Version is not long version)
                {
                    return MissingVersion();
                }

                var granted = await permissions.GetAsync(user.UserId, cancellationToken);
                return await SavedAsync(await submission.CancelAdjustmentAsync(id, version, input.Reason, granted.Contains(LeavePermissions.OpeningBalances), cancellationToken),
                    users, submission, created: false, cancellationToken);
            })
            .WithName("CancelLeaveAdjustment");

        group.MapGet("/{id:int}/history", async Task<IResult> (int id, LeaveAdjustmentService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (await service.GetAsync(id, cancellationToken) is null)
                {
                    return NotFound("The adjustment does not exist.");
                }

                var history = await service.GetHistoryAsync(id, cancellationToken);
                var names = await users.GetDisplayNamesAsync(history.Select(h => h.ChangedBy), cancellationToken);
                return TypedResults.Ok(history
                    .Select(h => new LeaveAdjustmentHistoryItem(h.ChangeType, h.Status, h.AdjustmentType, h.LeaveTypeId, h.LeaveTypeRuleId, h.Units, h.EffectiveDate,
                        h.Reason, h.ManualDocumentNumber, h.Comment, names.GetValueOrDefault(h.ChangedBy), h.ChangedDate))
                    .ToList());
            })
            .WithName("GetLeaveAdjustmentHistory");

        // Supporting documents, as for leave requests (multipart: file, description, replacesDocumentId).
        group.MapGet("/{id:int}/documents", async Task<IResult> (int id, LeaveDocumentService documents, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var result = await documents.ListAsync(DocumentOwnerRef.Adjustment(id), null, cancellationToken);
                if (result.Status != OperationStatus.Succeeded)
                {
                    return NotFound(result.Message!);
                }

                var names = await users.GetDisplayNamesAsync(result.Value!.Select(d => d.UploadedBy), cancellationToken);
                return TypedResults.Ok(result.Value!.Select(d => LeaveDocumentItem.From(d, names)).ToList());
            });

        group.MapPost("/{id:int}/documents", async Task<IResult> (int id, IFormFile? file, [FromForm] string? description, [FromForm] int? replacesDocumentId, LeaveDocumentService documents, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (file is null)
                {
                    return LeaveCaptureEndpoints.Validation([new FieldError("File", "Choose a file to upload.")]);
                }

                await using var content = file.OpenReadStream();
                var result = await documents.UploadAsync(DocumentOwnerRef.Adjustment(id), null, new DocumentUpload(file.FileName, file.ContentType, file.Length, content, description, replacesDocumentId), cancellationToken);
                if (result.Status != OperationStatus.Succeeded)
                {
                    return ToResult(result, document => document);
                }

                var names = await users.GetDisplayNamesAsync([result.Value!.UploadedBy], cancellationToken);
                return TypedResults.Created(
                    $"{BasePath}/{Number(id)}/documents/{Number(result.Value.Id)}/content",
                    LeaveDocumentItem.From(result.Value, names));
            })
            .DisableAntiforgery();

        group.MapGet("/{id:int}/documents/{documentId:int}/content", async Task<IResult> (int id, int documentId, LeaveDocumentService documents, CancellationToken cancellationToken) =>
            {
                var result = await documents.OpenAsync(DocumentOwnerRef.Adjustment(id), documentId, null, cancellationToken);
                return result.Status == OperationStatus.Succeeded
                    ? TypedResults.Stream(result.Value!.Content, result.Value.Document.ContentType, result.Value.Document.OriginalFileName)
                    : NotFound(result.Message!);
            });

        group.MapDelete("/{id:int}/documents/{documentId:int}", async Task<IResult> (int id, int documentId, LeaveDocumentService documents, CancellationToken cancellationToken) =>
            {
                var result = await documents.DeleteAsync(DocumentOwnerRef.Adjustment(id), documentId, null, cancellationToken);
                return result.Status == OperationStatus.Succeeded ? TypedResults.NoContent() : ToResult(result, document => document);
            });

        return endpoints;
    }

    private static async Task<bool> MayCaptureOpeningBalancesAsync(ICurrentUser user, CachedUserPermissions permissions, CancellationToken cancellationToken) =>
        (await permissions.GetAsync(user.UserId, cancellationToken)).Contains(LeavePermissions.OpeningBalances);

    private static IResult ToResult<T, TResponse>(OperationResult<T> result, Func<T, TResponse> map)
        where T : class => LeaveCaptureEndpoints.ToResult(result, map);

    private static async Task<LeaveAdjustmentResponse> ResponseAsync(LeaveAdjustment adjustment, IUserDirectory users, LeaveSubmissionService submission, CancellationToken cancellationToken) =>
        await LeaveAdjustmentResponse.FromAsync(adjustment, users, cancellationToken) with { Actions = await submission.ActionsForAsync(adjustment, cancellationToken) };

    private static async Task<IResult> SavedAsync(OperationResult<LeaveAdjustment> result, IUserDirectory users, LeaveSubmissionService submission, bool created, CancellationToken cancellationToken)
    {
        if (result.Status != OperationStatus.Succeeded)
        {
            return ToResult(result, adjustment => adjustment);
        }

        var response = await ResponseAsync(result.Value!, users, submission, cancellationToken);
        return created ? TypedResults.Created($"{BasePath}/{Number(response.Id)}", response) : TypedResults.Ok(response);
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static ProblemHttpResult MissingVersion() =>
        TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The record version is missing. Reload the page and try again.");

    private static ProblemHttpResult NotFound(string message) => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: message);
}

// JSON contracts. Units are signed: positive adds to the balance, negative removes. The page asks for encashed days
// as a positive number and sends them negated.

/// <param name="MayCaptureOpeningBalances">The user holds Capture Opening Balances (3310).</param>
internal sealed record AdjustmentContextResponse(CaptureContext Context, bool MayCaptureOpeningBalances);


/// <summary>The adjustment form. <see cref="AdjustmentId"/> (preview) is the draft being edited; <see cref="Version"/> is required to save edits.</summary>
internal record LeaveAdjustmentInput(
    int? AdjustmentId,
    long? Version,
    LeaveAdjustmentType? AdjustmentType,
    int? LeaveTypeId,
    int? LeaveTypeRuleId,
    decimal? Units,
    DateOnly? EffectiveDate,
    string? Reason,
    string? ManualDocumentNumber)
{
    public LeaveAdjustmentDetails ToDetails() =>
        new(AdjustmentType, LeaveTypeId, LeaveTypeRuleId, Units, EffectiveDate, Reason, ManualDocumentNumber);
}

internal sealed record NewLeaveAdjustmentInput(
    int? EmployeeId,
    LeaveAdjustmentType? AdjustmentType,
    int? LeaveTypeId,
    int? LeaveTypeRuleId,
    decimal? Units,
    DateOnly? EffectiveDate,
    string? Reason,
    string? ManualDocumentNumber)
    : LeaveAdjustmentInput(null, null, AdjustmentType, LeaveTypeId, LeaveTypeRuleId, Units, EffectiveDate, Reason, ManualDocumentNumber);

/// <param name="CurrentBalance">The chosen rule's available balance (posted less pending); <c>NewBalance</c> adds the units to it.</param>
internal sealed record AdjustmentPreviewResponse(
    bool CanSave,
    IReadOnlyDictionary<string, string[]> Errors,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<RuleBalance> Balances,
    int? TargetRuleId,
    decimal? CurrentBalance,
    decimal? NewBalance)
{
    public static AdjustmentPreviewResponse From(AdjustmentEvaluation evaluation) => new(
        evaluation.CanSave,
        evaluation.Errors
            .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
            .ToDictionary(group => group.Key, group => group.Select(error => error.Message).ToArray()),
        evaluation.Warnings,
        evaluation.Balances,
        evaluation.Target?.LeaveTypeRuleId,
        evaluation.Target?.Available,
        evaluation.NewBalance);
}

/// <param name="DocumentNumber">LA-{Id}.</param>
internal sealed record LeaveAdjustmentResponse(
    int Id,
    string DocumentNumber,
    long Version,
    int EmployeeId,
    LeaveAdjustmentType AdjustmentType,
    int LeaveTypeId,
    int LeaveTypeRuleId,
    decimal Units,
    BalanceUnit BalanceUnit,
    DateOnly EffectiveDate,
    string Reason,
    string? ManualDocumentNumber,
    LeaveAdjustmentSource Source,
    LeaveRequestStatus Status,
    string? DecisionBy,
    DateTime? DecisionDate,
    string? DecisionReason,
    int CapturedById,
    string? CapturedBy,
    DateTime CreatedDate,
    string? ModifiedBy,
    DateTime? ModifiedDate,
    string? CancelledBy,
    DateTime? CancelledDate,
    string? CancellationReason,
    TransactionActions? Actions = null)
{
    public static async Task<LeaveAdjustmentResponse> FromAsync(LeaveAdjustment adjustment, IUserDirectory users, CancellationToken cancellationToken)
    {
        var ids = new[] { (int?)adjustment.CreatedBy, adjustment.ModifiedBy, adjustment.CancelledBy, adjustment.DecisionBy }.OfType<int>();
        var names = await users.GetDisplayNamesAsync(ids, cancellationToken);
        string? Name(int? id) => id is int value ? names.GetValueOrDefault(value) : null;
        return new LeaveAdjustmentResponse(
            adjustment.Id,
            adjustment.DocumentNumber,
            adjustment.Version,
            adjustment.EmployeeId,
            adjustment.AdjustmentType,
            adjustment.LeaveTypeId,
            adjustment.LeaveTypeRuleId,
            adjustment.Units,
            adjustment.BalanceUnit,
            adjustment.EffectiveDate,
            adjustment.Reason,
            adjustment.ManualDocumentNumber,
            adjustment.Source,
            adjustment.Status,
            Name(adjustment.DecisionBy),
            adjustment.DecisionDate,
            adjustment.DecisionReason,
            adjustment.CreatedBy,
            Name(adjustment.CreatedBy),
            adjustment.CreatedDate,
            Name(adjustment.ModifiedBy),
            adjustment.ModifiedDate,
            Name(adjustment.CancelledBy),
            adjustment.CancelledDate,
            adjustment.CancellationReason);
    }
}

internal sealed record LeaveAdjustmentHistoryItem(
    LeaveRequestChangeType ChangeType,
    LeaveRequestStatus Status,
    LeaveAdjustmentType AdjustmentType,
    int LeaveTypeId,
    int LeaveTypeRuleId,
    decimal Units,
    DateOnly EffectiveDate,
    string Reason,
    string? ManualDocumentNumber,
    string? Comment,
    string? ChangedBy,
    DateTime ChangedDate);
