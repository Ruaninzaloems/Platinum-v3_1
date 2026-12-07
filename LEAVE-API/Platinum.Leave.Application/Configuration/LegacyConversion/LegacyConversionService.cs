using System.Globalization;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Application.Configuration.LegacyConversion;

/// <summary>Whether the legacy conversion may run now; <see cref="Reason"/> explains why not.</summary>
public sealed record ConversionStatus(bool Available, string? Reason, DateOnly? LeaveStartDate);

/// <summary>The Absence Types (legacy ids) and legacy Leave Schemes the user chose to convert.</summary>
public sealed record ConversionSelection(IReadOnlyList<int> AbsenceTypeIds, IReadOnlyList<int> SchemeIds);

public sealed record ConvertedLeaveType(int Id, int AbsenceTypeId, string Description, int RuleCount);

public sealed record ConvertedScheme(int Id, int LegacySchemeId, string Description, int LinkCount, IReadOnlyList<string> DroppedLinks);

public sealed record ConversionResult(
    DateOnly LeaveStartDate,
    IReadOnlyList<ConvertedLeaveType> LeaveTypes,
    IReadOnlyList<ConvertedScheme> Schemes,
    int SkippedLeaveTypes,
    int SkippedSchemes);

/// <summary>
/// One-off conversion of the legacy EMS Leave Types (Absence Types) and Leave Schemes into V2 (agreed 2026-11-09).
/// Available only once Leave Setup has leave enabled with a Leave Start Date, and only while no V2 Leave Type or Leave
/// Scheme exists. Everything is created in one transaction under the entitlement lock, with history rows of change type
/// Migrated. The legacy tables are only read.
/// </summary>
public sealed class LegacyConversionService(
    ILegacyConversionStore store,
    ILeaveSetupRepository setupRepository,
    ILeaveTypeLookups leaveTypeLookups,
    IConditionOfServiceLookup conditionsOfService,
    ILeaveTypeRepository leaveTypes,
    ILeaveSchemeRepository leaveSchemes,
    Employees.IEntitlementLock entitlementLock,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string SetupRequiredMessage =
        "Complete Leave Setup first: switch Enable Leave on and save a Leave Start Date. The conversion uses that date as the start of every converted record.";

    public const string AlreadyConfiguredMessage =
        "Leave Types or Leave Schemes already exist in Platinum Leave, so the legacy conversion is no longer available. It can only run once, before any V2 configuration is captured.";

    public const string NoLegacyMessage = "No legacy leave configuration (Absence Types) was found in EMS.";

    private const string LockMessage =
        "Another leave entitlement change is being saved right now, so the conversion did not run. Wait a moment, then try again.";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Today in the server's local calendar: the effective date of the history rows.</summary>
    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public async Task<ConversionStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var setup = await setupRepository.GetAsync(cancellationToken);
        if (setup is not { EnableLeave: true, LeaveStartDate: DateOnly startDate })
        {
            return new ConversionStatus(false, SetupRequiredMessage, setup?.LeaveStartDate);
        }

        if (await store.V2ConfigurationExistsAsync(cancellationToken))
        {
            return new ConversionStatus(false, AlreadyConfiguredMessage, startDate);
        }

        var legacy = await store.ReadLegacyAsync(cancellationToken);
        return legacy.AbsenceTypes.Count == 0
            ? new ConversionStatus(false, NoLegacyMessage, startDate)
            : new ConversionStatus(true, null, startDate);
    }

    /// <summary>What would be converted; Conflict (with the reason) when the conversion is not available.</summary>
    public async Task<OperationResult<ConversionPlan>> PreviewAsync(CancellationToken cancellationToken)
    {
        var status = await GetStatusAsync(cancellationToken);
        return status.Available
            ? OperationResult.Succeeded(await PlanAsync(status.LeaveStartDate!.Value, cancellationToken))
            : OperationResult.Conflict<ConversionPlan>(status.Reason!);
    }

    public async Task<OperationResult<ConversionResult>> ConvertAsync(ConversionSelection selection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selection);

        var status = await GetStatusAsync(cancellationToken);
        if (!status.Available)
        {
            return OperationResult.Conflict<ConversionResult>(status.Reason!);
        }

        var plan = await PlanAsync(status.LeaveStartDate!.Value, cancellationToken);
        var errors = ValidateSelection(plan, selection);
        if (errors.Count > 0)
        {
            return OperationResult.Invalid<ConversionResult>(errors);
        }

        var selectedTypes = plan.LeaveTypes.Where(type => selection.AbsenceTypeIds.Contains(type.AbsenceTypeId)).ToList();
        var selectedSchemes = plan.Schemes.Where(scheme => selection.SchemeIds.Contains(scheme.LegacySchemeId)).ToList();
        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        var today = Today;

        var createdTypes = new List<(PlannedLeaveType Plan, LeaveType Type)>();
        var createdSchemes = new List<(PlannedScheme Plan, LeaveScheme Scheme, IReadOnlyList<string> Dropped)>();
        try
        {
            await leaveTypes.ExecuteInTransactionAsync(async () =>
            {
                // Serialise with every other entitlement change, then re-check inside the lock that V2 is still empty.
                await entitlementLock.AcquireAsync(cancellationToken);
                if (await store.V2ConfigurationExistsAsync(cancellationToken))
                {
                    throw new ConversionUnavailableException(AlreadyConfiguredMessage);
                }

                foreach (var planned in selectedTypes)
                {
                    var type = LeaveType.Create(planned.Details!, userId, now);
                    foreach (var rule in planned.Rules)
                    {
                        type.AddRule(rule.Details, userId, now);
                    }

                    leaveTypes.Add(type);
                    createdTypes.Add((planned, type));
                }

                await leaveTypes.SaveChangesAsync(cancellationToken);
                foreach (var (_, type) in createdTypes)
                {
                    leaveTypes.AddHistory(LeaveTypeHistory.Capture(type, ConfigurationChangeType.Migrated, today, userId, now));
                    foreach (var rule in type.Rules.OrderBy(rule => rule.DeductionPriority))
                    {
                        leaveTypes.AddRuleHistory(LeaveTypeRuleHistory.Capture(rule, type.BalanceUnit, ConfigurationChangeType.Migrated, today, userId, now));
                    }
                }

                await leaveTypes.SaveChangesAsync(cancellationToken);

                var typeByAbsence = createdTypes.ToDictionary(item => item.Plan.AbsenceTypeId, item => item.Type);
                var periods = createdTypes.ToDictionary(
                    item => item.Type.Id,
                    item => new LeaveTypePeriod(item.Type.Id, item.Type.Description, item.Type.StartDate, item.Type.EndDate));
                foreach (var planned in selectedSchemes)
                {
                    var (inputs, dropped) = SchemeLinks(planned, typeByAbsence);
                    var scheme = LeaveScheme.Create(planned.Details!, userId, now);
                    var schemePlan = scheme.Plan(planned.Details!, inputs, periods, today);
                    if (!schemePlan.IsValid)
                    {
                        throw new ConversionFailedException(
                            $"Leave Scheme \"{planned.Details!.Description}\" could not be converted: " +
                            string.Join(" ", schemePlan.Errors.Select(error => error.Message)));
                    }

                    scheme.Apply(schemePlan, userId, now);
                    leaveSchemes.Add(scheme);
                    createdSchemes.Add((planned, scheme, dropped));
                }

                await leaveSchemes.SaveChangesAsync(cancellationToken);
                foreach (var (_, scheme, _) in createdSchemes)
                {
                    leaveSchemes.AddHistory(LeaveSchemeHistory.Capture(scheme, SchemeChangeType.Migrated, today, userId, now));
                    foreach (var link in scheme.Links)
                    {
                        leaveSchemes.AddLinkHistory(LeaveSchemeLeaveTypeHistory.Capture(link, SchemeLinkChangeType.Migrated, today, userId, now));
                    }
                }

                await leaveSchemes.SaveChangesAsync(cancellationToken);
            }, cancellationToken);
        }
        catch (ConversionUnavailableException exception)
        {
            return OperationResult.Conflict<ConversionResult>(exception.Message);
        }
        catch (ConversionFailedException exception)
        {
            return OperationResult.Invalid<ConversionResult>(string.Empty, exception.Message);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<ConversionResult>(LockMessage);
        }
        catch (UniqueConstraintViolationException)
        {
            // Only possible when someone captured V2 configuration at the same moment.
            return OperationResult.Conflict<ConversionResult>(AlreadyConfiguredMessage);
        }

        return OperationResult.Succeeded(new ConversionResult(
            status.LeaveStartDate!.Value,
            [.. createdTypes.Select(item => new ConvertedLeaveType(item.Type.Id, item.Plan.AbsenceTypeId, item.Type.Description, item.Type.Rules.Count))],
            [.. createdSchemes.Select(item => new ConvertedScheme(item.Scheme.Id, item.Plan.LegacySchemeId, item.Scheme.Description, item.Scheme.Links.Count, item.Dropped))],
            plan.LeaveTypes.Count - createdTypes.Count,
            plan.Schemes.Count - createdSchemes.Count));
    }

    private async Task<ConversionPlan> PlanAsync(DateOnly startDate, CancellationToken cancellationToken)
    {
        var legacy = await store.ReadLegacyAsync(cancellationToken);
        var classifications = await leaveTypeLookups.GetLeaveClassificationsAsync(cancellationToken);
        var conditions = await conditionsOfService.GetAllAsync(cancellationToken);
        return LegacyConversionPlanner.Plan(legacy, startDate, classifications, conditions);
    }

    private static List<FieldError> ValidateSelection(ConversionPlan plan, ConversionSelection selection)
    {
        var errors = new List<FieldError>();
        if (selection.AbsenceTypeIds.Count == 0)
        {
            errors.Add(new(nameof(ConversionSelection.AbsenceTypeIds), "Select at least one Leave Type to convert."));
        }

        foreach (var id in selection.AbsenceTypeIds.Distinct())
        {
            var type = plan.LeaveType(id);
            if (type is null || !type.CanConvert)
            {
                errors.Add(new(nameof(ConversionSelection.AbsenceTypeIds),
                    type is null
                        ? $"Legacy Absence Type {id.ToString(Invariant)} does not exist."
                        : $"\"{type.LegacyName}\" cannot be converted: {string.Join(" ", type.Reasons)}"));
            }
        }

        foreach (var id in selection.SchemeIds.Distinct())
        {
            var scheme = plan.Scheme(id);
            if (scheme is null || !scheme.CanConvert)
            {
                errors.Add(new(nameof(ConversionSelection.SchemeIds),
                    scheme is null
                        ? $"Legacy Leave Scheme {id.ToString(Invariant)} does not exist."
                        : $"\"{scheme.LegacyName}\" cannot be converted: {string.Join(" ", scheme.Reasons)}"));
            }
        }

        return errors;
    }

    /// <summary>
    /// Links for the converted Leave Types, each inside both the scheme's and the Leave Type's validity. Links to Leave
    /// Types that are not converted (not selected or not convertible) are dropped and reported.
    /// </summary>
    private static (List<SchemeLinkInput> Inputs, List<string> Dropped) SchemeLinks(
        PlannedScheme planned,
        Dictionary<int, LeaveType> typeByAbsence)
    {
        var details = planned.Details!;
        var schemeStart = details.StartDate!.Value;
        var schemeEnd = details.EndDate ?? ValueRules.OpenEndDate;
        var inputs = new List<SchemeLinkInput>();
        var dropped = new List<string>();
        foreach (var link in planned.Links)
        {
            if (!typeByAbsence.TryGetValue(link.AbsenceTypeId, out var type))
            {
                dropped.Add(link.Name);
                continue;
            }

            var start = type.StartDate > schemeStart ? type.StartDate : schemeStart;
            var end = type.EndDate < schemeEnd ? type.EndDate : schemeEnd;
            if (end < start)
            {
                dropped.Add(link.Name);
                continue;
            }

            inputs.Add(new SchemeLinkInput(null, type.Id, start, end == ValueRules.OpenEndDate ? null : end, Remove: false));
        }

        return (inputs, dropped);
    }

    // The audit columns store whole seconds; truncate so the returned value matches what was persisted.
    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }

    private sealed class ConversionUnavailableException(string message) : Exception(message);

    private sealed class ConversionFailedException(string message) : Exception(message);
}
