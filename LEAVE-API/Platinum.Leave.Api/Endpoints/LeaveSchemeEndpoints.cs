using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Authorization;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Api.Endpoints;

internal static class LeaveSchemeEndpoints
{
    public static IEndpointRouteBuilder MapLeaveSchemeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/schemes").WithTags("Leave Schemes").RequireAuthorization(LeavePolicies.For(LeavePermissions.LeaveSchemes));

        group.MapGet("", async (string? search, LeaveSchemeService service, CancellationToken cancellationToken) =>
            {
                var today = service.Today;
                var schemes = await service.SearchAsync(search, cancellationToken);
                var conditions = (await service.GetConditionsOfServiceAsync(cancellationToken)).ToDictionary(item => item.Id, item => item.Name);
                return TypedResults.Ok(schemes.Select(scheme => LeaveSchemeListItem.From(scheme, conditions, today)).ToList());
            })
            .WithName("SearchLeaveSchemes");

        // Payroll_ConditionOfService rows for the scheme's Condition of Service field.
        group.MapGet("/conditions-of-service", async (LeaveSchemeService service, CancellationToken cancellationToken) =>
                TypedResults.Ok((await service.GetConditionsOfServiceAsync(cancellationToken))
                    .Select(item => new ConditionOfServiceResponse(
                        item.Id,
                        item.Code,
                        item.Description,
                        item.Name,
                        item.Enabled,
                        item.StartDate,
                        item.EndDate == ValueRules.OpenEndDate ? null : item.EndDate))
                    .ToList()))
            .WithName("GetLeaveSchemeConditionsOfService");

        group.MapGet("/leave-type-options", async (LeaveSchemeService service, CancellationToken cancellationToken) =>
                TypedResults.Ok((await service.GetLeaveTypeOptionsAsync(cancellationToken)).Select(LeaveTypeOptionResponse.From).ToList()))
            .WithName("GetLeaveSchemeLeaveTypeOptions");

        group.MapGet("/{id:int}", async Task<IResult> (int id, LeaveSchemeService service, IUserDirectory users, CancellationToken cancellationToken) =>
                await service.GetAsync(id, cancellationToken) is { } scheme
                    ? TypedResults.Ok(await LeaveSchemeResponse.FromAsync(scheme, service, users, cancellationToken))
                    : NotFound("The leave scheme does not exist."))
            .WithName("GetLeaveScheme");

        group.MapPost("", async Task<IResult> (LeaveSchemeRequest request, LeaveSchemeService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var result = await service.CreateAsync(request.ToDetails(), request.ToLinks(), cancellationToken);
                return await ToResultAsync(result, service, users, created: true, cancellationToken);
            })
            .WithName("CreateLeaveScheme");

        group.MapPut("/{id:int}", async Task<IResult> (int id, LeaveSchemeRequest request, LeaveSchemeService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (request.Version is not long version)
                {
                    return MissingVersion();
                }

                var result = await service.UpdateAsync(
                    id, version, request.ToDetails(), request.ToLinks(), ExtrasConfirmationRequest.ToConfirmation(request.Confirmation), cancellationToken);
                return await ToResultAsync(result, service, users, created: false, cancellationToken);
            })
            .WithName("UpdateLeaveScheme");

        group.MapPost("/{id:int}/end", async Task<IResult> (int id, EndLeaveSchemeRequest request, LeaveSchemeService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                if (request.Version is not long version)
                {
                    return MissingVersion();
                }

                var result = await service.EndAsync(id, version, request.EndDate, ExtrasConfirmationRequest.ToConfirmation(request.Confirmation), cancellationToken);
                return await ToResultAsync(result, service, users, created: false, cancellationToken);
            })
            .WithName("EndLeaveScheme");

        group.MapGet("/{id:int}/history", async Task<IResult> (int id, LeaveSchemeService service, CancellationToken cancellationToken) =>
                await service.GetHistoryAsync(id, cancellationToken) is { } entries
                    ? TypedResults.Ok(entries)
                    : NotFound("The leave scheme does not exist."))
            .WithName("GetLeaveSchemeHistory");

        return endpoints;
    }

    private static async Task<IResult> ToResultAsync(
        OperationResult<LeaveScheme> result,
        LeaveSchemeService service,
        IUserDirectory users,
        bool created,
        CancellationToken cancellationToken)
    {
        switch (result.Status)
        {
            case OperationStatus.Succeeded:
                var response = await LeaveSchemeResponse.FromAsync(result.Value!, service, users, cancellationToken);
                return created
                    ? TypedResults.Created($"/api/leave/schemes/{response.Id.ToString(CultureInfo.InvariantCulture)}", response)
                    : TypedResults.Ok(response);
            case OperationStatus.Invalid:
                return TypedResults.ValidationProblem(result.Errors
                    .GroupBy(error => FieldName(error.Field))
                    .ToDictionary(errors => errors.Key, errors => errors.Select(error => error.Message).ToArray()));
            case OperationStatus.Conflict:
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message);
            case OperationStatus.ConfirmationRequired:
                return ExtrasImpactResults.ConfirmationRequired(result);
            default:
                return NotFound(result.Message ?? "The leave scheme does not exist.");
        }
    }

    /// <summary>"Links[2].StartDate" → "links[2].startDate"; plain names are camel-cased.</summary>
    internal static string FieldName(string field) =>
        string.Join('.', field.Split('.').Select(part => JsonNamingPolicy.CamelCase.ConvertName(part)));

    private static ProblemHttpResult NotFound(string message) => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: message);

    private static ProblemHttpResult MissingVersion() =>
        TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The record version is missing. Reload the page and try again.");
}

// JSON contracts of /api/leave/schemes. Dates are yyyy-MM-dd; a null endDate means open-ended.

/// <summary>A requested link: id null adds a Leave Type; remove=true removes an existing one.</summary>
internal sealed record LeaveSchemeLinkRequest(int? Id, int? LeaveTypeId, DateOnly? StartDate, DateOnly? EndDate, bool Remove);

/// <summary>Scheme header plus the full list of its links; <see cref="Version"/> is required for updates.</summary>
internal sealed record LeaveSchemeRequest(
    long? Version,
    string? Description,
    int? ConditionOfServiceId,
    DateOnly? StartDate,
    DateOnly? EndDate,
    IReadOnlyList<LeaveSchemeLinkRequest>? Links,
    ExtrasConfirmationRequest? Confirmation = null)
{
    public LeaveSchemeDetails ToDetails() => new(Description, ConditionOfServiceId, StartDate, EndDate);

    public IReadOnlyList<SchemeLinkInput> ToLinks() =>
        [.. (Links ?? []).Select(link => new SchemeLinkInput(link.Id, link.LeaveTypeId, link.StartDate, link.EndDate, link.Remove))];
}

internal sealed record EndLeaveSchemeRequest(long? Version, DateOnly? EndDate, ExtrasConfirmationRequest? Confirmation = null);

/// <param name="Name">Display text: "Code – Description".</param>
internal sealed record ConditionOfServiceResponse(
    int Id,
    string Code,
    string Description,
    string Name,
    bool Enabled,
    DateOnly StartDate,
    DateOnly? EndDate);

internal sealed record LeaveSchemeListItem(
    int Id,
    string Description,
    int ConditionOfServiceId,
    string? ConditionOfService,
    DateOnly StartDate,
    DateOnly? EndDate,
    string Status,
    int CurrentLeaveTypeCount,
    int LinkCount)
{
    public static LeaveSchemeListItem From(LeaveSchemeSummary summary, IReadOnlyDictionary<int, string> conditions, DateOnly today) => new(
        summary.Id,
        summary.Description,
        summary.ConditionOfServiceId,
        conditions.GetValueOrDefault(summary.ConditionOfServiceId),
        summary.StartDate,
        summary.EndDate == ValueRules.OpenEndDate ? null : summary.EndDate,
        LeaveSchemeResponse.StatusOf(summary.StartDate, summary.EndDate, today),
        summary.CurrentLeaveTypeCount,
        summary.LinkCount);
}

internal sealed record LeaveTypeOptionResponse(
    int Id,
    string Description,
    LeaveBaseType LeaveBaseType,
    BalanceUnit BalanceUnit,
    DateOnly StartDate,
    DateOnly? EndDate,
    bool IsActive,
    string AccrualSummary,
    string ForfeitSummary)
{
    public static LeaveTypeOptionResponse From(LeaveTypeOption option) => new(
        option.Id,
        option.Description,
        option.LeaveBaseType,
        option.BalanceUnit,
        option.StartDate,
        option.EndDate == ValueRules.OpenEndDate ? null : option.EndDate,
        option.IsActive,
        option.AccrualSummary,
        option.ForfeitSummary);
}

/// <param name="Status">"Active", "Future" or "Ended" relative to <paramref name="Today"/>.</param>
internal sealed record LeaveSchemeLinkResponse(
    int Id,
    int LeaveTypeId,
    DateOnly StartDate,
    DateOnly? EndDate,
    string Status,
    bool HasTakenEffect,
    DateOnly RemovalEndDate);

/// <param name="Today">Effective date the server records for changes made now.</param>
/// <param name="UsageChecksAvailable">False until employee references can be checked (employee phase).</param>
internal sealed record LeaveSchemeResponse(
    int Id,
    long Version,
    string Description,
    int ConditionOfServiceId,
    DateOnly StartDate,
    DateOnly? EndDate,
    string Status,
    IReadOnlyList<LeaveSchemeLinkResponse> Links,
    DateOnly Today,
    bool UsageChecksAvailable,
    int CreatedBy,
    string? CreatedByName,
    DateTime CreatedDate,
    int? ModifiedBy,
    string? ModifiedByName,
    DateTime? ModifiedDate)
{
    public static string StatusOf(DateOnly start, DateOnly end, DateOnly today) =>
        today < start ? "Future" : today > end ? "Ended" : "Active";

    public static async Task<LeaveSchemeResponse> FromAsync(
        LeaveScheme scheme,
        LeaveSchemeService service,
        IUserDirectory users,
        CancellationToken cancellationToken)
    {
        var today = service.Today;
        var names = await users.GetDisplayNamesAsync(new[] { scheme.CreatedBy, scheme.ModifiedBy }.OfType<int>(), cancellationToken);
        string? NameOf(int? userId) => userId is int id ? names.GetValueOrDefault(id) : null;

        return new LeaveSchemeResponse(
            scheme.Id,
            scheme.Version,
            scheme.Description,
            scheme.ConditionOfServiceId,
            scheme.StartDate,
            scheme.IsOpenEnded ? null : scheme.EndDate,
            StatusOf(scheme.StartDate, scheme.EndDate, today),
            [.. scheme.Links
                .OrderBy(link => link.StartDate)
                .ThenBy(link => link.Id)
                .Select(link => new LeaveSchemeLinkResponse(
                    link.Id,
                    link.LeaveTypeId,
                    link.StartDate,
                    link.IsOpenEnded ? null : link.EndDate,
                    StatusOf(link.StartDate, link.EndDate, today),
                    link.HasTakenEffect(today),
                    LeaveScheme.RemovalEndDate(link, today)))],
            today,
            service.UsageChecksAvailable,
            scheme.CreatedBy,
            NameOf(scheme.CreatedBy),
            scheme.CreatedDate,
            scheme.ModifiedBy,
            NameOf(scheme.ModifiedBy),
            scheme.ModifiedDate);
    }
}
