using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Application.PositionApprovals;
using Platinum.Leave.Domain.PositionApprovals;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// /api/leave/position-approvals (permission 3311): Leave approval roles of positions, and the reporting lines and acting
/// appointments shared with Overtime. Changes answer with the change set id; the page then reloads what it shows.
/// </summary>
internal static class PositionApprovalEndpoints
{
    public static IEndpointRouteBuilder MapPositionApprovalEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/position-approvals")
            .WithTags("Position Approval Setup")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.PositionApprovals))
            .AddEndpointFilter<ApprovalConfigurationChangedFilter>();

        group.MapGet("", async (PositionApprovalService service, CancellationToken cancellationToken) =>
            {
                var snapshot = await service.LoadAsync(cancellationToken);
                var views = await PositionApprovalViews.CreateAsync(snapshot, service, cancellationToken);
                return TypedResults.Ok(new PositionApprovalOverviewResponse(
                    snapshot.Today,
                    snapshot.Schema.CanEdit,
                    snapshot.Schema.Problems,
                    views.Departments.Values.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(OrganisationOption.From).ToList(),
                    views.Divisions.Values.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(OrganisationOption.From).ToList(),
                    snapshot.Positions.Values
                        .Where(position => position.IsActive)
                        .OrderBy(position => position.Description, StringComparer.OrdinalIgnoreCase)
                        .Select(views.ListItem)
                        .ToList(),
                    views.Exceptions.Count(e => e.Severity == IssueSeverity.Error),
                    views.Exceptions.Count(e => e.Severity == IssueSeverity.Warning)));
            })
            .WithName("GetPositionApprovalOverview");

        group.MapGet("/exceptions", async (PositionApprovalService service, CancellationToken cancellationToken) =>
            {
                var snapshot = await service.LoadAsync(cancellationToken);
                var views = await PositionApprovalViews.CreateAsync(snapshot, service, cancellationToken);
                return TypedResults.Ok(new PositionExceptionsResponse(
                    snapshot.Today,
                    snapshot.Schema.CanEdit,
                    snapshot.Schema.Problems,
                    views.Exceptions
                        .OrderBy(e => e.Severity)
                        .ThenBy(e => e.Code)
                        .Select(views.Exception)
                        .ToList()));
            })
            .WithName("GetPositionApprovalExceptions");

        group.MapGet("/employees", async (string? search, PositionApprovalService service, CancellationToken cancellationToken) =>
                TypedResults.Ok((await service.SearchEmployeesAsync(search, cancellationToken))
                    .Select(e => new ActingEmployeeOption(e.Id, e.EmpCode, e.FullName))
                    .ToList()))
            .WithName("SearchActingEmployees");

        group.MapGet("/{positionId:int}", async Task<IResult> (
                int positionId,
                PositionApprovalService service,
                IUserDirectory users,
                CancellationToken cancellationToken) =>
            {
                var snapshot = await service.LoadAsync(cancellationToken);
                if (!snapshot.Positions.ContainsKey(positionId))
                {
                    return NotFound("The position does not exist.");
                }

                var views = await PositionApprovalViews.CreateAsync(snapshot, service, cancellationToken);
                return TypedResults.Ok(await views.DetailAsync(positionId, service, users, cancellationToken));
            })
            .WithName("GetPositionApproval");

        group.MapPut("/{positionId:int}/roles", async Task<IResult> (
                int positionId,
                PositionRolesRequest request,
                PositionApprovalService service,
                CancellationToken cancellationToken) =>
                ToResult(await service.SaveRolesAsync(positionId, request.Version, request.IsRecommender, request.IsApprover, cancellationToken)))
            .WithName("SavePositionApprovalRoles");

        group.MapPost("/{positionId:int}/superior", async Task<IResult> (
                int positionId,
                ChangeSuperiorRequest request,
                PositionApprovalService service,
                CancellationToken cancellationToken) =>
                request.EffectiveDate is not DateOnly effective
                    ? Validation("effectiveDate", "The effective date is required.")
                    : ToResult(await service.ChangeSuperiorAsync(positionId, request.SuperiorPositionId, effective, request.ExpectedSuperiorPositionId, cancellationToken, request.NewLineOnly ?? false)))
            .WithName("ChangePositionSuperior");

        group.MapPost("/reporting-lines/end", async Task<IResult> (
                EndReportingLineRequest request,
                PositionApprovalService service,
                CancellationToken cancellationToken) =>
                ToResult(await service.EndReportingLineAsync(request.Key, request.EndDate, cancellationToken)))
            .WithName("EndReportingLine");

        group.MapPost("/reporting-lines/delete", async Task<IResult> (
                ReportingLineKeyRequest request,
                PositionApprovalService service,
                CancellationToken cancellationToken) =>
                ToResult(await service.DeleteReportingLineAsync(request.Key, cancellationToken)))
            .WithName("DeleteReportingLine");

        group.MapPost("/{positionId:int}/acting", async Task<IResult> (
                int positionId,
                AddActingRequest request,
                PositionApprovalService service,
                CancellationToken cancellationToken) =>
            {
                if (request.EmployeeId is not int employeeId)
                {
                    return Validation("employeeId", "Select an employee.");
                }

                return request.StartDate is not DateOnly start
                    ? Validation("startDate", "The start date is required.")
                    : ToResult(await service.AddActingAsync(positionId, employeeId, start, request.EndDate, cancellationToken));
            })
            .WithName("AddActingAppointment");

        group.MapPost("/acting/end", async Task<IResult> (
                EndActingRequest request,
                PositionApprovalService service,
                CancellationToken cancellationToken) =>
                ToResult(await service.EndActingAsync(request.Key, request.EndDate, cancellationToken)))
            .WithName("EndActingAppointment");

        group.MapPost("/acting/delete", async Task<IResult> (
                ActingKeyRequest request,
                PositionApprovalService service,
                CancellationToken cancellationToken) =>
                ToResult(await service.DeleteActingAsync(request.Key, cancellationToken)))
            .WithName("DeleteActingAppointment");

        return endpoints;
    }

    internal static IResult ToResult(OperationResult<PositionApprovalChange> result) => result.Status switch
    {
        OperationStatus.Succeeded => TypedResults.Ok(new PositionApprovalChangeResponse(result.Value!.ChangeSetId)),
        OperationStatus.Invalid => TypedResults.ValidationProblem(result.Errors
            .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
            .ToDictionary(errors => errors.Key, errors => errors.Select(error => error.Message).ToArray())),
        OperationStatus.Conflict => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message),
        _ => NotFound(result.Message ?? "The position does not exist."),
    };

    private static ValidationProblem Validation(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static ProblemHttpResult NotFound(string message) => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: message);
}

/// <summary>Builds the JSON views of one snapshot (names, holders, statuses and exceptions).</summary>
internal sealed class PositionApprovalViews
{
    private readonly PositionApprovalSnapshot snapshot;

    private PositionApprovalViews(
        PositionApprovalSnapshot snapshot,
        IReadOnlyDictionary<int, OrganisationUnit> departments,
        IReadOnlyDictionary<int, OrganisationUnit> divisions)
    {
        this.snapshot = snapshot;
        Departments = departments;
        Divisions = divisions;
        Exceptions = StructureIssueFinder.Find(snapshot);
    }

    public IReadOnlyDictionary<int, OrganisationUnit> Departments { get; }

    public IReadOnlyDictionary<int, OrganisationUnit> Divisions { get; }

    public IReadOnlyList<StructureIssue> Exceptions { get; }

    public static async Task<PositionApprovalViews> CreateAsync(PositionApprovalSnapshot snapshot, PositionApprovalService service, CancellationToken cancellationToken)
    {
        var departments = (await service.GetDepartmentsAsync(cancellationToken)).ToDictionary(d => d.Id);
        var divisions = (await service.GetDivisionsAsync(cancellationToken)).ToDictionary(d => d.Id);
        return new PositionApprovalViews(snapshot, departments, divisions);
    }

    public PositionHolderView Holder(int positionId)
    {
        var holder = snapshot.HolderOf(positionId, snapshot.Today);
        var incumbent = snapshot.Positions.GetValueOrDefault(positionId)?.IncumbentEmployeeId;
        int? incumbentId = incumbent is > 0 ? incumbent : null;
        var employee = holder.EmployeeId is int holderId ? snapshot.Employees.GetValueOrDefault(holderId) : null;
        return new PositionHolderView(
            holder.EmployeeId,
            holder.EmployeeId is int known ? employee?.FullName ?? snapshot.EmployeeNameOf(known) : null,
            employee?.EmpCode,
            holder.IsActing,
            holder.IsVacant,
            holder.IsAmbiguous,
            incumbentId,
            incumbentId is int permanent ? snapshot.EmployeeNameOf(permanent) : null);
    }

    public PositionListItem ListItem(PositionInfo position)
    {
        var role = snapshot.Roles.GetValueOrDefault(position.Id);
        var superiors = snapshot.SuperiorLinesOn(position.Id, snapshot.Today);
        var superior = superiors.Count == 1 ? superiors[0].SuperiorPositionId : (int?)null;
        return new PositionListItem(
            position.Id,
            position.Code,
            position.Description,
            position.DepartmentId,
            Departments.GetValueOrDefault(position.DepartmentId)?.Name,
            position.DivisionId,
            position.DivisionId is int division ? Divisions.GetValueOrDefault(division)?.Name : null,
            position.IsActive,
            Holder(position.Id),
            role?.IsRecommender ?? false,
            role?.IsApprover ?? false,
            superior,
            superior is int s ? snapshot.NameOf(s) : superiors.Count > 1 ? "More than one (see exceptions)" : null,
            snapshot.Structure.Lines.Count(line => line.SuperiorPositionId == position.Id && line.Covers(snapshot.Today)),
            Exceptions.Count(e => e.PositionIds.Contains(position.Id)));
    }

    public PositionExceptionView Exception(StructureIssue exception) =>
        new(exception.Code, exception.Severity,
            [.. exception.PositionIds.Select(id => new PositionReference(id, snapshot.NameOf(id)))],
            exception.Message);

    public async Task<PositionApprovalDetailResponse> DetailAsync(
        int positionId,
        PositionApprovalService service,
        IUserDirectory users,
        CancellationToken cancellationToken)
    {
        var today = snapshot.Today;
        var canEdit = snapshot.Schema.CanEdit;
        var position = snapshot.Positions[positionId];
        var role = snapshot.Roles.GetValueOrDefault(positionId);
        var roleHistory = await service.GetRoleHistoryAsync(positionId, cancellationToken);
        var changes = snapshot.Changes
            .Where(c => c.PositionId == positionId || c.SubordinatePositionId == positionId)
            .OrderByDescending(c => c.Id)
            .ToList();
        var userIds = roleHistory.Select(h => h.ChangedBy)
            .Concat(changes.Select(c => c.ChangedBy))
            .Concat(new[] { role?.CreatedBy, role?.ModifiedBy }.OfType<int>())
            .Distinct();
        var names = await users.GetDisplayNamesAsync(userIds, cancellationToken);

        ReportingLineView Line(ReportingLine line) => new(
            line.SuperiorPositionId,
            snapshot.NameOf(line.SuperiorPositionId),
            line.SubordinatePositionId,
            snapshot.NameOf(line.SubordinatePositionId),
            line.StartDate,
            line.EndDate,
            PeriodStatus(line.StartDate, line.EndDate, today),
            canEdit && (line.EndDate is null || line.EndDate >= today),
            canEdit && line.StartDate >= today,
            line.HasTimeOfDay);

        return new PositionApprovalDetailResponse(
            today,
            canEdit,
            snapshot.Schema.Problems,
            ListItem(position),
            new PositionRolesView(
                role?.Version,
                role?.IsRecommender ?? false,
                role?.IsApprover ?? false,
                role is null ? null : role.ModifiedBy ?? role.CreatedBy,
                role is null ? null : names.GetValueOrDefault(role.ModifiedBy ?? role.CreatedBy),
                role?.ModifiedDate ?? role?.CreatedDate),
            [.. snapshot.Structure.Lines.Where(l => l.SubordinatePositionId == positionId).OrderByDescending(l => l.StartDate).Select(Line)],
            [.. snapshot.Structure.Lines.Where(l => l.SuperiorPositionId == positionId)
                .OrderBy(l => PeriodStatus(l.StartDate, l.EndDate, today) == "Ended" ? 1 : 0)
                .ThenBy(l => snapshot.NameOf(l.SubordinatePositionId), StringComparer.OrdinalIgnoreCase)
                .Select(Line)],
            [.. snapshot.ActingIn(positionId).OrderByDescending(a => a.StartDate).Select(a => new ActingView(
                a.PositionId,
                a.EmployeeId,
                snapshot.Employees.GetValueOrDefault(a.EmployeeId)?.FullName ?? a.EmployeeName,
                snapshot.Employees.GetValueOrDefault(a.EmployeeId)?.EmpCode,
                a.StartDate,
                a.EndDate,
                PeriodStatus(a.StartDate, a.EndDate, today),
                canEdit && (a.EndDate is null || a.EndDate >= today),
                canEdit && a.StartDate >= today,
                a.HasTimeOfDay))],
            [.. Exceptions.Where(e => e.PositionIds.Contains(positionId)).OrderBy(e => e.Severity).Select(Exception)],
            [.. roleHistory.Reverse().Select(h => new RoleHistoryView(
                h.Id, h.PreviousIsRecommender, h.IsRecommender, h.PreviousIsApprover, h.IsApprover,
                h.ChangedBy, names.GetValueOrDefault(h.ChangedBy), h.ChangedDate))],
            [.. changes.Select(c => new StructureChangeView(
                c.Id, c.ChangeSetId, c.ItemKind, c.ChangeType, Describe(c), c.StartDate, c.PreviousEndDate, c.EndDate,
                c.ChangedBy, names.GetValueOrDefault(c.ChangedBy), c.ChangedDate))]);
    }

    private string Describe(PositionStructureChange change) => change.ItemKind switch
    {
        StructureItemKind.Anchor => $"Position approval configuration created for {snapshot.NameOf(change.PositionId)}",
        StructureItemKind.ReportingLine => $"{snapshot.NameOf(change.SubordinatePositionId!.Value)} reports to {snapshot.NameOf(change.PositionId)}",
        _ => $"{snapshot.EmployeeNameOf(change.ActingEmployeeId!.Value)} acts in {snapshot.NameOf(change.PositionId)}",
    };

    private static string PeriodStatus(DateOnly start, DateOnly? end, DateOnly today) =>
        end is DateOnly last && last < today ? "Ended" : start > today ? "Future" : "Current";
}

// ---- JSON contracts (dates yyyy-MM-dd; a null end date is open-ended) ---------------------------------------------

internal sealed record PositionRolesRequest(long? Version, bool IsRecommender, bool IsApprover);

/// <param name="SuperiorPositionId">The new superior; null removes the reporting line from the effective date.</param>
/// <param name="ExpectedSuperiorPositionId">The superior on the effective date when the page was opened (null = none).</param>
/// <param name="NewLineOnly">Add Position: refused when the position already reports to one on or after the effective date.</param>
internal sealed record ChangeSuperiorRequest(int? SuperiorPositionId, DateOnly? EffectiveDate, int? ExpectedSuperiorPositionId, bool? NewLineOnly = null);

internal record ReportingLineKeyRequest(int SuperiorPositionId, int SubordinatePositionId, DateOnly StartDate, DateOnly? ExpectedEndDate)
{
    public ReportingLineKey Key => new(SuperiorPositionId, SubordinatePositionId, StartDate, ExpectedEndDate);
}

internal sealed record EndReportingLineRequest(int SuperiorPositionId, int SubordinatePositionId, DateOnly StartDate, DateOnly? ExpectedEndDate, DateOnly? EndDate)
    : ReportingLineKeyRequest(SuperiorPositionId, SubordinatePositionId, StartDate, ExpectedEndDate);

internal sealed record AddActingRequest(int? EmployeeId, DateOnly? StartDate, DateOnly? EndDate);

internal record ActingKeyRequest(int PositionId, int EmployeeId, DateOnly StartDate, DateOnly? ExpectedEndDate)
{
    public ActingKey Key => new(PositionId, EmployeeId, StartDate, ExpectedEndDate);
}

internal sealed record EndActingRequest(int PositionId, int EmployeeId, DateOnly StartDate, DateOnly? ExpectedEndDate, DateOnly? EndDate)
    : ActingKeyRequest(PositionId, EmployeeId, StartDate, ExpectedEndDate);

internal sealed record PositionApprovalChangeResponse(Guid? ChangeSetId);

internal sealed record OrganisationOption(int Id, string Name, int? DepartmentId, bool Enabled)
{
    public static OrganisationOption From(OrganisationUnit unit) => new(unit.Id, unit.Name, unit.DepartmentId, unit.Enabled);
}

internal sealed record PositionReference(int Id, string Description);

internal sealed record ActingEmployeeOption(int Id, string? EmpCode, string Name);

/// <summary>Who holds the position today: an active acting employee replaces the permanent incumbent.</summary>
internal sealed record PositionHolderView(
    int? EmployeeId,
    string? EmployeeName,
    string? EmpCode,
    bool IsActing,
    bool IsVacant,
    bool IsAmbiguous,
    int? IncumbentEmployeeId,
    string? IncumbentName);

internal sealed record PositionListItem(
    int Id,
    string? Code,
    string Description,
    int DepartmentId,
    string? Department,
    int? DivisionId,
    string? Division,
    bool IsActive,
    PositionHolderView Holder,
    bool IsLeaveRecommender,
    bool IsLeaveApprover,
    int? SuperiorPositionId,
    string? Superior,
    int SubordinateCount,
    int ExceptionCount);

internal sealed record PositionApprovalOverviewResponse(
    DateOnly Today,
    bool CanEditStructure,
    IReadOnlyList<string> SchemaProblems,
    IReadOnlyList<OrganisationOption> Departments,
    IReadOnlyList<OrganisationOption> Divisions,
    IReadOnlyList<PositionListItem> Positions,
    int ErrorCount,
    int WarningCount);

internal sealed record PositionExceptionView(
    StructureIssueCode Code,
    IssueSeverity Severity,
    IReadOnlyList<PositionReference> Positions,
    string Message);

internal sealed record PositionExceptionsResponse(
    DateOnly Today,
    bool CanEditStructure,
    IReadOnlyList<string> SchemaProblems,
    IReadOnlyList<PositionExceptionView> Exceptions);

/// <param name="Version">Null when the position has no role row yet.</param>
internal sealed record PositionRolesView(
    long? Version,
    bool IsRecommender,
    bool IsApprover,
    int? LastChangedBy,
    string? LastChangedByName,
    DateTime? LastChanged);

/// <param name="Status">Current, Future or Ended.</param>
internal sealed record ReportingLineView(
    int SuperiorPositionId,
    string Superior,
    int SubordinatePositionId,
    string Subordinate,
    DateOnly StartDate,
    DateOnly? EndDate,
    string Status,
    bool CanEnd,
    bool CanDelete,
    bool HasTimeOfDay);

internal sealed record ActingView(
    int PositionId,
    int EmployeeId,
    string EmployeeName,
    string? EmpCode,
    DateOnly StartDate,
    DateOnly? EndDate,
    string Status,
    bool CanEnd,
    bool CanDelete,
    bool HasTimeOfDay);

internal sealed record RoleHistoryView(
    long Id,
    bool? PreviousIsRecommender,
    bool IsRecommender,
    bool? PreviousIsApprover,
    bool IsApprover,
    int ChangedBy,
    string? ChangedByName,
    DateTime ChangedDate);

internal sealed record StructureChangeView(
    long Id,
    Guid ChangeSetId,
    StructureItemKind ItemKind,
    StructureChangeType ChangeType,
    string Description,
    DateOnly? StartDate,
    DateOnly? PreviousEndDate,
    DateOnly? EndDate,
    int ChangedBy,
    string? ChangedByName,
    DateTime ChangedDate);

internal sealed record PositionApprovalDetailResponse(
    DateOnly Today,
    bool CanEditStructure,
    IReadOnlyList<string> SchemaProblems,
    PositionListItem Position,
    PositionRolesView Roles,
    IReadOnlyList<ReportingLineView> ReportsTo,
    IReadOnlyList<ReportingLineView> ReportingHere,
    IReadOnlyList<ActingView> Acting,
    IReadOnlyList<PositionExceptionView> Exceptions,
    IReadOnlyList<RoleHistoryView> RoleHistory,
    IReadOnlyList<StructureChangeView> Changes);
