using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Authorization;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveDays;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// Capture Leave (HR): /api/leave/capture, for any employee. Request Leave (Self-Service): /api/leave/self-service,
/// always for the logged-in user's own employee (User_UserDetail.EmpID). Drafts are saved, then submitted for approval;
/// a submitted request can be edited before its first approval, and cancelled while pending (approved leave only by
/// its final approver or the Leave Master Approver).
/// </summary>
internal static class LeaveCaptureEndpoints
{
    public static IEndpointRouteBuilder MapLeaveCaptureEndpoints(this IEndpointRouteBuilder endpoints)
    {
        MapHr(endpoints.MapGroup("/api/leave/capture").WithTags("Capture Leave (HR)")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.CaptureLeave)));
        MapSelfService(endpoints.MapGroup("/api/leave/self-service").WithTags("Request Leave (Self-Service)")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.SelfService)));
        return endpoints;
    }

    private static void MapHr(RouteGroupBuilder group)
    {
        group.MapGet("/employees", async (string? search, IEmployeeLeaveDataReader employees, CancellationToken cancellationToken) =>
                TypedResults.Ok(SearchEmployees((await employees.LoadAsync(cancellationToken)).Employees, search)))
            .WithName("SearchCaptureEmployees");

        group.MapGet("/employees/{employeeId:int}/context", async Task<IResult> (int employeeId, LeaveCaptureService service, CancellationToken cancellationToken) =>
                ToResult(await service.GetContextAsync(employeeId, cancellationToken), context => context))
            .WithName("GetCaptureContext");

        group.MapPost("/employees/{employeeId:int}/preview", async Task<IResult> (int employeeId, LeaveRequestInput input, LeaveCaptureService service, CancellationToken cancellationToken) =>
                ToResult(await service.PreviewAsync(employeeId, input.ToDetails(), input.RequestId, cancellationToken), LeaveCapturePreviewResponse.From))
            .WithName("PreviewCapturedLeave");

        group.MapGet("/requests", async (int? employeeId, LeaveRequestStatus? status, DateOnly? from, DateOnly? to, LeaveCaptureService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.SearchAsync(new LeaveRequestSearch(employeeId, status is { } s ? [s] : null, from, to), cancellationToken)))
            .WithName("SearchCapturedLeave");

        group.MapPost("/requests", async Task<IResult> (NewLeaveRequestInput input, LeaveCaptureService service, LeaveSubmissionService submission, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (input.EmployeeId is not int employeeId)
                {
                    return Validation([new FieldError("EmployeeId", "Employee is required.")]);
                }

                return await SavedAsync(await service.CreateDraftAsync(LeaveRequestSource.Hr, employeeId, input.ToDetails(), cancellationToken), users, submission, "/api/leave/capture", created: true, cancellationToken);
            })
            .WithName("CreateCapturedLeave");

        MapRequest(group, "/api/leave/capture", ownEmployee: null);
    }

    private static void MapSelfService(RouteGroupBuilder group)
    {
        group.MapGet("/context", async Task<IResult> (LeaveCaptureService service, ICurrentUser user, IUserEmployeeLink link, CancellationToken cancellationToken) =>
                await link.GetEmployeeIdAsync(user.UserId, cancellationToken) is int employeeId
                    ? ToResult(await service.GetContextAsync(employeeId, cancellationToken), context => context)
                    : NotAnEmployee())
            .WithName("GetMyCaptureContext");

        // My Calendar: the user's shifts, public holidays and leave of every active status.
        group.MapGet("/calendar", async Task<IResult> (DateOnly from, DateOnly to, LeaveCalendarService calendar, ICurrentUser user, IUserEmployeeLink link, CancellationToken cancellationToken) =>
                await link.GetEmployeeIdAsync(user.UserId, cancellationToken) is int employeeId
                    ? ToResult(await calendar.GetAsync(employeeId, from, to, null, cancellationToken), result => result)
                    : NotAnEmployee())
            .WithName("GetMyCalendar");

        group.MapPost("/preview", async Task<IResult> (LeaveRequestInput input, LeaveCaptureService service, ICurrentUser user, IUserEmployeeLink link, CancellationToken cancellationToken) =>
                await link.GetEmployeeIdAsync(user.UserId, cancellationToken) is int employeeId
                    ? ToResult(await service.PreviewAsync(employeeId, input.ToDetails(), input.RequestId, cancellationToken), LeaveCapturePreviewResponse.From)
                    : NotAnEmployee())
            .WithName("PreviewMyLeave");

        group.MapGet("/requests", async Task<IResult> (LeaveCaptureService service, ICurrentUser user, IUserEmployeeLink link, CancellationToken cancellationToken) =>
                await link.GetEmployeeIdAsync(user.UserId, cancellationToken) is int employeeId
                    ? TypedResults.Ok(await service.SearchAsync(new LeaveRequestSearch(employeeId, null, null, null), cancellationToken))
                    : NotAnEmployee())
            .WithName("ListMyLeave");

        group.MapPost("/requests", async Task<IResult> (LeaveRequestInput input, LeaveCaptureService service, LeaveSubmissionService submission, ICurrentUser user, IUserEmployeeLink link, IUserDirectory users, CancellationToken cancellationToken) =>
                await link.GetEmployeeIdAsync(user.UserId, cancellationToken) is int employeeId
                    ? await SavedAsync(await service.CreateDraftAsync(LeaveRequestSource.SelfService, employeeId, input.ToDetails(), cancellationToken), users, submission, "/api/leave/self-service", created: true, cancellationToken)
                    : NotAnEmployee())
            .WithName("CreateMyLeave");

        MapRequest(group, "/api/leave/self-service", ownEmployee: async (user, link, cancellationToken) => await link.GetEmployeeIdAsync(user.UserId, cancellationToken));
    }

    /// <summary>
    /// Read, edit, cancel and history of one request. <paramref name="ownEmployee"/> (Self-Service) limits access to the
    /// user's own employee; a user who is not an employee is refused, and another employee's request reads as not found.
    /// </summary>
    private static void MapRequest(RouteGroupBuilder group, string basePath, Func<ICurrentUser, IUserEmployeeLink, CancellationToken, Task<int?>>? ownEmployee)
    {
        async Task<(bool Allowed, int? Restriction)> ScopeAsync(ICurrentUser user, IUserEmployeeLink link, CancellationToken cancellationToken)
        {
            if (ownEmployee is null)
            {
                return (true, null);
            }

            var employeeId = await ownEmployee(user, link, cancellationToken);
            return (employeeId is not null, employeeId);
        }

        group.MapGet("/requests/{id:int}", async Task<IResult> (int id, LeaveCaptureService service, LeaveSubmissionService submission, ICurrentUser user, IUserEmployeeLink link, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var (allowed, restriction) = await ScopeAsync(user, link, cancellationToken);
                if (!allowed)
                {
                    return NotAnEmployee();
                }

                return await service.GetAsync(id, restriction, cancellationToken) is { } request
                    ? TypedResults.Ok(await ResponseAsync(request, users, submission, cancellationToken))
                    : NotFound("The leave request does not exist.");
            });

        // A draft, or a submitted request before its first approval (it is then resubmitted: a new approval round).
        group.MapPut("/requests/{id:int}", async Task<IResult> (int id, LeaveRequestInput input, LeaveSubmissionService submission, ICurrentUser user, IUserEmployeeLink link, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var (allowed, restriction) = await ScopeAsync(user, link, cancellationToken);
                if (!allowed)
                {
                    return NotAnEmployee();
                }

                if (input.Version is not long version)
                {
                    return MissingVersion();
                }

                return await SavedAsync(await submission.UpdateRequestAsync(id, version, input.ToDetails(), restriction, cancellationToken), users, submission, basePath, created: false, cancellationToken);
            });

        group.MapPost("/requests/{id:int}/submit", async Task<IResult> (int id, SubmitTransactionInput input, LeaveSubmissionService submission, ICurrentUser user, IUserEmployeeLink link, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var (allowed, restriction) = await ScopeAsync(user, link, cancellationToken);
                if (!allowed)
                {
                    return NotAnEmployee();
                }

                if (input.Version is not long version)
                {
                    return MissingVersion();
                }

                return await SavedAsync(await submission.SubmitRequestAsync(id, version, restriction, cancellationToken), users, submission, basePath, created: false, cancellationToken);
            });

        // A draft; a pending request (through its approval run); approved leave (final approver or Master Approver only).
        group.MapPost("/requests/{id:int}/cancel", async Task<IResult> (int id, CancelLeaveRequestInput input, LeaveSubmissionService submission, ICurrentUser user, IUserEmployeeLink link, CachedUserPermissions permissions, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var (allowed, restriction) = await ScopeAsync(user, link, cancellationToken);
                if (!allowed)
                {
                    return NotAnEmployee();
                }

                if (input.Version is not long version)
                {
                    return MissingVersion();
                }

                var granted = await permissions.GetAsync(user.UserId, cancellationToken);
                return await SavedAsync(await submission.CancelRequestAsync(id, version, input.Reason, restriction, cancellationToken), users, submission, basePath, created: false, cancellationToken);
            });

        group.MapGet("/requests/{id:int}/history", async Task<IResult> (int id, LeaveCaptureService service, ICurrentUser user, IUserEmployeeLink link, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var (allowed, restriction) = await ScopeAsync(user, link, cancellationToken);
                if (!allowed)
                {
                    return NotAnEmployee();
                }

                if (await service.GetAsync(id, restriction, cancellationToken) is null)
                {
                    return NotFound("The leave request does not exist.");
                }

                var history = await service.GetHistoryAsync(id, cancellationToken);
                var names = await users.GetDisplayNamesAsync(history.Select(h => h.ChangedBy), cancellationToken);
                return TypedResults.Ok(history
                    .Select(h => new LeaveRequestHistoryItem(h.ChangeType, h.Status, h.LeaveTypeId, h.StartDate, h.EndDate, h.TotalUnits, h.Comment, names.GetValueOrDefault(h.ChangedBy), h.ChangedDate))
                    .ToList());
            });

        // Supporting documents (multipart upload: file, description, replacesDocumentId). The global middleware still
        // requires the X-XSRF-TOKEN header, so the per-endpoint form antiforgery check is off, as for the scheme import.
        group.MapGet("/requests/{id:int}/documents", async Task<IResult> (int id, LeaveDocumentService documents, ICurrentUser user, IUserEmployeeLink link, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var (allowed, restriction) = await ScopeAsync(user, link, cancellationToken);
                if (!allowed)
                {
                    return NotAnEmployee();
                }

                var result = await documents.ListAsync(DocumentOwnerRef.Request(id), restriction, cancellationToken);
                if (result.Status != OperationStatus.Succeeded)
                {
                    return NotFound(result.Message!);
                }

                var names = await users.GetDisplayNamesAsync(result.Value!.Select(d => d.UploadedBy), cancellationToken);
                return TypedResults.Ok(result.Value!.Select(d => LeaveDocumentItem.From(d, names)).ToList());
            });

        group.MapPost("/requests/{id:int}/documents", async Task<IResult> (int id, IFormFile? file, [FromForm] string? description, [FromForm] int? replacesDocumentId, LeaveDocumentService documents, ICurrentUser user, IUserEmployeeLink link, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var (allowed, restriction) = await ScopeAsync(user, link, cancellationToken);
                if (!allowed)
                {
                    return NotAnEmployee();
                }

                if (file is null)
                {
                    return Validation([new FieldError("File", "Choose a file to upload.")]);
                }

                await using var content = file.OpenReadStream();
                var result = await documents.UploadAsync(DocumentOwnerRef.Request(id), restriction, new DocumentUpload(file.FileName, file.ContentType, file.Length, content, description, replacesDocumentId), cancellationToken);
                if (result.Status != OperationStatus.Succeeded)
                {
                    return ToResult(result, document => document);
                }

                var names = await users.GetDisplayNamesAsync([result.Value!.UploadedBy], cancellationToken);
                return TypedResults.Created(
                    $"{basePath}/requests/{id.ToString(CultureInfo.InvariantCulture)}/documents/{result.Value.Id.ToString(CultureInfo.InvariantCulture)}/content",
                    LeaveDocumentItem.From(result.Value, names));
            })
            .DisableAntiforgery();

        group.MapGet("/requests/{id:int}/documents/{documentId:int}/content", async Task<IResult> (int id, int documentId, LeaveDocumentService documents, ICurrentUser user, IUserEmployeeLink link, CancellationToken cancellationToken) =>
            {
                var (allowed, restriction) = await ScopeAsync(user, link, cancellationToken);
                if (!allowed)
                {
                    return NotAnEmployee();
                }

                var result = await documents.OpenAsync(DocumentOwnerRef.Request(id), documentId, restriction, cancellationToken);
                return result.Status == OperationStatus.Succeeded
                    ? TypedResults.Stream(result.Value!.Content, result.Value.Document.ContentType, result.Value.Document.OriginalFileName)
                    : NotFound(result.Message!);
            });

        group.MapDelete("/requests/{id:int}/documents/{documentId:int}", async Task<IResult> (int id, int documentId, LeaveDocumentService documents, ICurrentUser user, IUserEmployeeLink link, CancellationToken cancellationToken) =>
            {
                var (allowed, restriction) = await ScopeAsync(user, link, cancellationToken);
                if (!allowed)
                {
                    return NotAnEmployee();
                }

                var result = await documents.DeleteAsync(DocumentOwnerRef.Request(id), documentId, restriction, cancellationToken);
                return result.Status == OperationStatus.Succeeded ? TypedResults.NoContent() : ToResult(result, document => document);
            });
    }

    /// <summary>
    /// The employee picker: name, employee code or Employee ID (also as EMS prints it, zero-padded, e.g. 00000349).
    /// An exact Employee ID or code comes first, then the rest by name; at most 50.
    /// </summary>
    internal static List<CaptureEmployeeOption> SearchEmployees(IEnumerable<EmployeeRecord> employees, string? search)
    {
        var text = search?.Trim() ?? string.Empty;
        int? id = text.Length > 0 && text.All(char.IsAsciiDigit) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
        return employees
            .Where(e => text.Length == 0
                || e.Id == id
                || e.FullName.Contains(text, StringComparison.OrdinalIgnoreCase)
                || (e.EmpCode?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderBy(e => e.Id == id || string.Equals(e.EmpCode, text, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .Select(e => new CaptureEmployeeOption(e.Id, e.EmpCode, e.FullName, e.EndDate))
            .ToList();
    }

    internal static IResult ToResult<T, TResponse>(OperationResult<T> result, Func<T, TResponse> map)
        where T : class => result.Status switch
        {
            OperationStatus.Succeeded => TypedResults.Ok(map(result.Value!)),
            OperationStatus.Invalid => Validation(result.Errors),
            OperationStatus.Conflict => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message),
            OperationStatus.Forbidden => TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: result.Message),
            _ => NotFound(result.Message ?? "Not found."),
        };

    private static async Task<LeaveRequestResponse> ResponseAsync(LeaveRequest request, IUserDirectory users, LeaveSubmissionService submission, CancellationToken cancellationToken) =>
        await LeaveRequestResponse.FromAsync(request, users, cancellationToken) with { Actions = await submission.ActionsForAsync(request, cancellationToken) };

    private static async Task<IResult> SavedAsync(OperationResult<LeaveRequest> result, IUserDirectory users, LeaveSubmissionService submission, string basePath, bool created, CancellationToken cancellationToken)
    {
        if (result.Status != OperationStatus.Succeeded)
        {
            return ToResult(result, request => request);
        }

        var response = await ResponseAsync(result.Value!, users, submission, cancellationToken);
        return created
            ? TypedResults.Created($"{basePath}/requests/{response.Id.ToString(CultureInfo.InvariantCulture)}", response)
            : TypedResults.Ok(response);
    }

    internal static IResult Validation(IReadOnlyList<FieldError> errors) =>
        TypedResults.ValidationProblem(errors
            .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
            .ToDictionary(group => group.Key, group => group.Select(error => error.Message).ToArray()));

    private static ProblemHttpResult NotAnEmployee() =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Your user is not linked to an employee record, so you cannot request leave. Ask HR to link your user to your employee number.");

    private static ProblemHttpResult MissingVersion() =>
        TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The record version is missing. Reload the page and try again.");

    private static ProblemHttpResult NotFound(string message) => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: message);
}

// JSON contracts. Dates are yyyy-MM-dd; enums are strings.

internal sealed record CaptureEmployeeOption(int Id, string? EmpCode, string FullName, DateOnly? EndDate);

/// <summary>The capture form. <see cref="RequestId"/> (preview) is the draft being edited; <see cref="Version"/> is required to save edits.</summary>
internal record LeaveRequestInput(
    int? RequestId,
    long? Version,
    int? LeaveTypeId,
    DateOnly? StartDate,
    DateOnly? EndDate,
    bool? FirstDayIsHalfDay,
    bool? LastDayIsHalfDay,
    int? LeaveReasonId,
    string? ManualDocumentNumber,
    string? Notes)
{
    public LeaveRequestDetails ToDetails() =>
        new(LeaveTypeId, StartDate, EndDate, FirstDayIsHalfDay ?? false, LastDayIsHalfDay ?? false, LeaveReasonId, ManualDocumentNumber, Notes);
}

internal sealed record NewLeaveRequestInput(
    int? EmployeeId,
    int? LeaveTypeId,
    DateOnly? StartDate,
    DateOnly? EndDate,
    bool? FirstDayIsHalfDay,
    bool? LastDayIsHalfDay,
    int? LeaveReasonId,
    string? ManualDocumentNumber,
    string? Notes)
    : LeaveRequestInput(null, null, LeaveTypeId, StartDate, EndDate, FirstDayIsHalfDay, LastDayIsHalfDay, LeaveReasonId, ManualDocumentNumber, Notes);

internal sealed record CancelLeaveRequestInput(long? Version, string? Reason);

/// <param name="Version">The version of the draft as read; Submit refuses a newer one.</param>
internal sealed record SubmitTransactionInput(long? Version);

internal sealed record LeaveDayItem(
    DateOnly Date,
    string? ShiftName,
    decimal? ScheduledHours,
    bool? IsWorkingDay,
    string? PublicHoliday,
    decimal Portion,
    decimal ChargedUnits,
    DayExclusion Exclusion);

internal sealed record AllocationItem(DateOnly Date, int LeaveTypeRuleId, decimal Units, bool IsNegative);

internal sealed record LeaveCapturePreviewResponse(
    bool CanSave,
    IReadOnlyDictionary<string, string[]> Errors,
    IReadOnlyList<string> Warnings,
    decimal? TotalUnits,
    BalanceUnit? BalanceUnit,
    IReadOnlyList<LeaveDayItem> Days,
    IReadOnlyList<AllocationItem> Allocations,
    decimal Shortfall,
    IReadOnlyList<RuleBalance> Balances,
    bool DocumentRequired,
    string? DocumentRequirementReason)
{
    public static LeaveCapturePreviewResponse From(CaptureEvaluation evaluation) => new(
        evaluation.CanSave,
        evaluation.Errors
            .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
            .ToDictionary(group => group.Key, group => group.Select(error => error.Message).ToArray()),
        evaluation.Warnings,
        evaluation.Calculation?.TotalUnits,
        evaluation.Calculation?.Rules.Unit,
        evaluation.Calculation?.Days
            .Select(day => new LeaveDayItem(day.Date, day.Schedule?.ShiftName, day.Schedule?.ScheduledHours, day.Schedule?.IsWorkingDay,
                day.PublicHoliday?.Sources[0].Description, day.Portion, day.ChargedUnits, day.Exclusion))
            .ToList() ?? [],
        evaluation.Allocation?.Allocations.Select(a => new AllocationItem(a.Date, a.LeaveTypeRuleId, a.Units, a.IsNegative)).ToList() ?? [],
        evaluation.Allocation?.Shortfall ?? 0m,
        evaluation.Balances,
        evaluation.DocumentRequirement?.Required ?? false,
        evaluation.DocumentRequirement?.Reason);
}

internal sealed record LeaveRequestDayItem(
    DateOnly Date,
    bool IsActive,
    string? ShiftName,
    decimal? ScheduledHours,
    string? PublicHoliday,
    decimal Portion,
    decimal ChargedUnits,
    DayExclusion Exclusion);

/// <param name="Id">Also the system Document Number.</param>
internal sealed record LeaveRequestResponse(
    int Id,
    long Version,
    int EmployeeId,
    int LeaveTypeId,
    LeaveRequestSource Source,
    LeaveRequestStatus Status,
    DateOnly StartDate,
    DateOnly EndDate,
    bool FirstDayIsHalfDay,
    bool LastDayIsHalfDay,
    int? LeaveReasonId,
    string? LeaveReasonDescription,
    string? ManualDocumentNumber,
    string? Notes,
    LeaveBaseType LeaveBaseType,
    bool IncludePublicHolidays,
    BalanceUnit BalanceUnit,
    decimal TotalUnits,
    IReadOnlyList<LeaveRequestDayItem> Days,
    string? CapturedBy,
    DateTime CreatedDate,
    string? ModifiedBy,
    DateTime? ModifiedDate,
    string? CancelledBy,
    DateTime? CancelledDate,
    string? CancellationReason,
    TransactionActions? Actions = null)
{
    public static async Task<LeaveRequestResponse> FromAsync(LeaveRequest request, IUserDirectory users, CancellationToken cancellationToken)
    {
        var ids = new[] { (int?)request.CreatedBy, request.ModifiedBy, request.CancelledBy }.OfType<int>();
        var names = await users.GetDisplayNamesAsync(ids, cancellationToken);
        string? Name(int? id) => id is int value ? names.GetValueOrDefault(value) : null;
        return new LeaveRequestResponse(
            request.Id,
            request.Version,
            request.EmployeeId,
            request.LeaveTypeId,
            request.Source,
            request.Status,
            request.StartDate,
            request.EndDate,
            request.FirstDayIsHalfDay,
            request.LastDayIsHalfDay,
            request.LeaveReasonId,
            request.LeaveReasonDescription,
            request.ManualDocumentNumber,
            request.Notes,
            request.LeaveBaseType,
            request.IncludePublicHolidays,
            request.BalanceUnit,
            request.TotalUnits,
            [.. request.Days.OrderBy(day => day.LeaveDate).Select(day => new LeaveRequestDayItem(
                day.LeaveDate, day.IsActive, day.ShiftName, day.ScheduledHours, day.PublicHolidayName, day.Portion, day.ChargedUnits, day.Exclusion))],
            Name(request.CreatedBy),
            request.CreatedDate,
            Name(request.ModifiedBy),
            request.ModifiedDate,
            Name(request.CancelledBy),
            request.CancelledDate,
            request.CancellationReason);
    }
}

internal sealed record LeaveRequestHistoryItem(
    LeaveRequestChangeType ChangeType,
    LeaveRequestStatus Status,
    int LeaveTypeId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal TotalUnits,
    string? Comment,
    string? ChangedBy,
    DateTime ChangedDate);

internal sealed record LeaveDocumentItem(
    int Id,
    string FileName,
    string? Description,
    string ContentType,
    long SizeBytes,
    int? ReplacesDocumentId,
    string? UploadedBy,
    DateTime UploadedDate)
{
    public static LeaveDocumentItem From(LeaveDocument document, IReadOnlyDictionary<int, string> names) => new(
        document.Id,
        document.OriginalFileName,
        document.Description,
        document.ContentType,
        document.SizeBytes,
        document.ReplacesDocumentId,
        names.GetValueOrDefault(document.UploadedBy),
        document.UploadedDate);
}
