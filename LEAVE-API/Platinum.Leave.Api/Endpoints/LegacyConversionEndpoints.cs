using System.Globalization;
using System.Text.Json;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.Configuration.LegacyConversion;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// The one-off conversion of the legacy EMS Leave Types and Leave Schemes (Configuration › Leave › Legacy Conversion).
/// Needs both the Leave Types and the Leave Schemes permission, because it creates both.
/// </summary>
internal static class LegacyConversionEndpoints
{
    public static IEndpointRouteBuilder MapLegacyConversionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/legacy-conversion").WithTags("Legacy Conversion")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.LeaveTypes))
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.LeaveSchemes));

        group.MapGet("/status", async (LegacyConversionService service, CancellationToken cancellationToken) =>
            {
                var status = await service.GetStatusAsync(cancellationToken);
                return TypedResults.Ok(new ConversionStatusResponse(status.Available, status.Reason, status.LeaveStartDate));
            })
            .WithName("GetLegacyConversionStatus");

        group.MapGet("/preview", async Task<IResult> (
                LegacyConversionService service,
                ILeaveTypeLookups lookups,
                CancellationToken cancellationToken) =>
            {
                var result = await service.PreviewAsync(cancellationToken);
                if (result.Status != OperationStatus.Succeeded)
                {
                    return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message);
                }

                var classifications = (await lookups.GetLeaveClassificationsAsync(cancellationToken)).ToDictionary(item => item.Id, item => item.Name);
                return TypedResults.Ok(ConversionPreviewResponse.From(result.Value!, classifications));
            })
            .WithName("PreviewLegacyConversion");

        group.MapPost("/convert", async Task<IResult> (
                ConvertRequest request,
                LegacyConversionService service,
                CancellationToken cancellationToken) =>
            {
                var result = await service.ConvertAsync(
                    new ConversionSelection(request.AbsenceTypeIds ?? [], request.SchemeIds ?? []), cancellationToken);
                return result.Status switch
                {
                    OperationStatus.Succeeded => TypedResults.Ok(result.Value),
                    OperationStatus.Invalid => TypedResults.ValidationProblem(result.Errors
                        .GroupBy(error => JsonNamingPolicy.CamelCase.ConvertName(error.Field))
                        .ToDictionary(errors => errors.Key, errors => errors.Select(error => error.Message).ToArray())),
                    _ => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: result.Message),
                };
            })
            .WithName("RunLegacyConversion");

        return endpoints;
    }
}

internal sealed record ConvertRequest(IReadOnlyList<int>? AbsenceTypeIds, IReadOnlyList<int>? SchemeIds);

internal sealed record ConversionStatusResponse(bool Available, string? Reason, DateOnly? LeaveStartDate);

internal sealed record ConversionPreviewResponse(
    DateOnly LeaveStartDate,
    IReadOnlyList<string> Notes,
    IReadOnlyList<PlannedLeaveTypeResponse> LeaveTypes,
    IReadOnlyList<PlannedSchemeResponse> Schemes)
{
    public static ConversionPreviewResponse From(ConversionPlan plan, IReadOnlyDictionary<int, string> classifications) => new(
        plan.StartDate,
        LegacyConversionPlanner.GeneralNotes,
        [.. plan.LeaveTypes.Select(type => PlannedLeaveTypeResponse.From(type, classifications))],
        [.. plan.Schemes.Select(PlannedSchemeResponse.From)]);
}

/// <param name="Settings">The converted header settings as label/value pairs, for display.</param>
internal sealed record PlannedLeaveTypeResponse(
    int AbsenceTypeId,
    string LegacyName,
    bool CanConvert,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Warnings,
    string? Description,
    string? Classification,
    DateOnly? StartDate,
    DateOnly? EndDate,
    IReadOnlyList<SettingResponse> Settings,
    IReadOnlyList<PlannedRuleResponse> Rules,
    IReadOnlyList<SkippedRuleResponse> SkippedRules)
{
    public static PlannedLeaveTypeResponse From(PlannedLeaveType type, IReadOnlyDictionary<int, string> classifications)
    {
        var details = type.Details;
        var settings = new List<SettingResponse>();
        if (details is not null)
        {
            settings.Add(new("Leave Base Type", LeaveTypeLabels.Of(details.LeaveBaseType!.Value)));
            settings.Add(new("Include Public Holidays", LeaveTypeLabels.YesNo(details.IncludePublicHolidays)));
            settings.Add(new("Leave Cycle", Cycle(details)));
            settings.Add(new("Negative Balance", details.AllowNegativeBalance
                ? details.NegativeBalanceLimit is decimal limit ? $"Yes (limit {LeaveTypeLabels.Number(limit)} days)" : "Yes"
                : "No"));
            settings.Add(new("Encashment", Encashment(details)));
            settings.Add(new("Encash on Termination", LeaveTypeLabels.YesNo(details.EncashOnTermination)));
            settings.Add(new("Balance on Payslip", LeaveTypeLabels.YesNo(details.DisplayBalanceOnPayslip)));
            settings.Add(new("Document Required", LeaveTypeLabels.YesNo(details.DocumentRequired)));
        }

        return new PlannedLeaveTypeResponse(
            type.AbsenceTypeId,
            type.LegacyName,
            type.CanConvert,
            type.Reasons,
            type.Warnings,
            details?.Description,
            details?.LeaveClassificationId is int id ? classifications.GetValueOrDefault(id) : null,
            details?.StartDate,
            details?.EndDate,
            settings,
            [.. type.Rules.Select((rule, index) => PlannedRuleResponse.From(rule, index + 1))],
            [.. type.SkippedRules.Select(rule => new SkippedRuleResponse(rule.Name, rule.Reason))]);
    }

    private static string Cycle(LeaveTypeDetails details)
    {
        var months = details.CycleLengthMonths!.Value;
        var length = months % 12 == 0 && months >= 12
            ? $"{(months / 12).ToString(CultureInfo.InvariantCulture)} year{(months == 12 ? string.Empty : "s")}"
            : $"{months.ToString(CultureInfo.InvariantCulture)} months";
        var basis = LeaveTypeLabels.Of(details.CycleStartBasis!.Value);
        return details.CycleStartDate is DateOnly start ? $"{length} from {LeaveTypeLabels.Date(start)} ({basis})" : $"{length}, {basis}";
    }

    private static string Encashment(LeaveTypeDetails details)
    {
        if (!details.AllowEncashment)
        {
            return "No";
        }

        var limits = new List<string>();
        if (details.MinEncashment is decimal min)
        {
            limits.Add($"min {LeaveTypeLabels.Number(min)}");
        }

        if (details.MaxEncashment is decimal max)
        {
            limits.Add($"max {LeaveTypeLabels.Number(max)}");
        }

        return limits.Count == 0 ? "Yes" : $"Yes ({string.Join(", ", limits)} days)";
    }
}

internal sealed record SettingResponse(string Label, string Value);

internal sealed record SkippedRuleResponse(string Name, string Reason);

/// <param name="PaymentNeedsCheck">True for Half Pay and No Pay, which the legacy data often has wrong.</param>
internal sealed record PlannedRuleResponse(
    int Priority,
    string Description,
    string ServicePeriod,
    string Accrual,
    string? MaxAccumulation,
    string Forfeit,
    string PaymentType,
    bool PaymentNeedsCheck,
    string Commitment,
    DateOnly StartDate,
    DateOnly? EndDate,
    IReadOnlyList<string> Warnings)
{
    public static PlannedRuleResponse From(PlannedRule rule, int priority)
    {
        var details = rule.Details;
        var unit = LeaveTypeLabels.Of(details.ServiceUnit!.Value).ToLowerInvariant();
        var from = details.ServiceFrom!.Value.ToString(CultureInfo.InvariantCulture);
        var servicePeriod = details.ServiceTo is int to
            ? $"{from} to {to.ToString(CultureInfo.InvariantCulture)} {unit}"
            : $"{from} {unit} onwards";
        var forfeit = details.ForfeitUnusedLeave == true
            ? details.AllowCarryForward == true && details.CarryForwardExpiryDays is int days
                ? $"Yes, carried forward for {days.ToString(CultureInfo.InvariantCulture)} days"
                : "Yes"
            : "No";
        var payment = details.PaymentType!.Value;

        return new PlannedRuleResponse(
            priority,
            details.Description!,
            servicePeriod,
            $"{LeaveTypeLabels.Number(details.AccrualAmount!.Value)} days, {LeaveTypeLabels.Of(details.AccrualInterval!.Value)}",
            LeaveTypeLabels.Number(details.MaxAccumulation),
            forfeit,
            LeaveTypeLabels.Of(payment),
            payment != Domain.Configuration.LeaveTypes.PaymentType.FullPay,
            LeaveTypeLabels.YesNo(details.Commitment),
            details.StartDate!.Value,
            details.EndDate,
            rule.Warnings);
    }
}

internal sealed record PlannedSchemeResponse(
    int LegacySchemeId,
    string LegacyName,
    bool CanConvert,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Warnings,
    string? Description,
    string? ConditionOfService,
    DateOnly? StartDate,
    DateOnly? EndDate,
    IReadOnlyList<PlannedSchemeLinkResponse> Links)
{
    public static PlannedSchemeResponse From(PlannedScheme scheme) => new(
        scheme.LegacySchemeId,
        scheme.LegacyName,
        scheme.CanConvert,
        scheme.Reasons,
        scheme.Warnings,
        scheme.Details?.Description,
        scheme.ConditionOfService,
        scheme.Details?.StartDate,
        scheme.Details?.EndDate,
        [.. scheme.Links.Select(link => new PlannedSchemeLinkResponse(link.AbsenceTypeId, link.Name, link.LeaveTypeCanConvert))]);
}

internal sealed record PlannedSchemeLinkResponse(int AbsenceTypeId, string Name, bool LeaveTypeCanConvert);
