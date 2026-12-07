using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Application.Configuration.LeaveSchemes;

/// <summary>A Leave Type as offered on the scheme page, with its inherited rules summarised.</summary>
public sealed record LeaveTypeOption(
    int Id,
    string Description,
    LeaveBaseType LeaveBaseType,
    BalanceUnit BalanceUnit,
    DateOnly StartDate,
    DateOnly EndDate,
    bool IsActive,
    string AccrualSummary,
    string ForfeitSummary);

/// <summary>
/// Leave Scheme configuration: description, validity and the Leave Types it contains (rules inherited without
/// overrides). Each save applies header and link changes together with their history in one transaction, using the
/// signed-in user and today's date as the effective date. Saved schemes are ended, never deleted.
/// </summary>
public sealed class LeaveSchemeService(
    ILeaveSchemeRepository repository,
    ILeaveSchemeUsage usage,
    IConditionOfServiceLookup conditionsOfService,
    IUserDirectory users,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    ILeaveSchemeAssignments schemeAssignments,
    IEntitlementLock entitlementLock,
    ISchemeExtrasReconciliation extrasReconciliation,
    EntitlementChangeGate entitlementGate)
{
    public const string UniqueDescriptionIndex = "UX_Leave_Scheme_Description";
    public const string UniqueOpenLinkIndex = "UX_Leave_SchemeLeaveType_Type_Open";

    private const string ChangedMessage =
        "This leave scheme was changed by another user after you opened it. Reload it to see their changes, then make your edits again.";

    private const string DuplicateMessage = "A leave scheme with this description already exists (including ended schemes).";

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    /// <summary>False until employee assignment, balance and transaction checks can be made (employee phase).</summary>
    public bool UsageChecksAvailable => usage.IsAvailable;

    public Task<IReadOnlyList<LeaveSchemeSummary>> SearchAsync(string? search, CancellationToken cancellationToken) =>
        repository.SearchAsync(string.IsNullOrWhiteSpace(search) ? null : search.Trim(), Today, cancellationToken);

    public Task<LeaveScheme?> GetAsync(int id, CancellationToken cancellationToken) => repository.GetAsync(id, cancellationToken);

    public Task<IReadOnlyList<ConditionOfServiceItem>> GetConditionsOfServiceAsync(CancellationToken cancellationToken) =>
        conditionsOfService.GetAllAsync(cancellationToken);

    public async Task<IReadOnlyList<LeaveTypeOption>> GetLeaveTypeOptionsAsync(CancellationToken cancellationToken)
    {
        var today = Today;
        var types = await repository.GetLeaveTypesAsync(cancellationToken);
        return [.. types
            .OrderBy(type => type.Description)
            .Select(type => new LeaveTypeOption(
                type.Id,
                type.Description,
                type.LeaveBaseType,
                type.BalanceUnit,
                type.StartDate,
                type.EndDate,
                type.StartDate <= today && today <= type.EndDate,
                LeaveTypeRuleSummaries.Accrual(type, today),
                LeaveTypeRuleSummaries.Forfeit(type, today)))];
    }

    public async Task<OperationResult<LeaveScheme>> CreateAsync(
        LeaveSchemeDetails details,
        IReadOnlyList<SchemeLinkInput> links,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(links);

        var headerErrors = details.Validate();
        if (headerErrors.Count > 0)
        {
            return OperationResult.Invalid<LeaveScheme>([.. headerErrors, .. LinkShapeErrors(links)]);
        }

        var now = UtcNowToTheSecond();
        var scheme = LeaveScheme.Create(details, currentUser.UserId, now);
        var plan = scheme.Plan(details, [.. links.Where(link => link.Id is null)], await LeaveTypePeriodsAsync(cancellationToken), Today);
        var errors = plan.Errors.ToList();
        errors.AddRange(await ConditionOfServiceErrorsAsync(details.ConditionOfServiceId, currentId: null, cancellationToken));
        if (links.Any(link => link.Id is not null))
        {
            errors.Add(new("Links", "A new scheme cannot contain existing links. Reload the page and try again."));
        }

        if (errors.Count == 0 && await repository.DescriptionExistsAsync(plan.Header.Description!, null, cancellationToken))
        {
            errors.Add(new(nameof(LeaveSchemeDetails.Description), DuplicateMessage));
        }

        if (errors.Count > 0)
        {
            return OperationResult.Invalid<LeaveScheme>(errors);
        }

        var changes = scheme.Apply(plan, currentUser.UserId, now);
        try
        {
            await repository.ExecuteInTransactionAsync(async () =>
            {
                repository.Add(scheme);
                await repository.SaveChangesAsync(cancellationToken);
                repository.AddHistory(LeaveSchemeHistory.Capture(scheme, SchemeChangeType.Created, Today, currentUser.UserId, now));
                foreach (var link in changes.Added)
                {
                    repository.AddLinkHistory(LeaveSchemeLeaveTypeHistory.Capture(link, SchemeLinkChangeType.Added, Today, currentUser.UserId, now));
                }

                await repository.SaveChangesAsync(cancellationToken);
            }, cancellationToken);
        }
        catch (UniqueConstraintViolationException exception) when (exception.IsConstraint(UniqueDescriptionIndex))
        {
            return OperationResult.Invalid<LeaveScheme>(nameof(LeaveSchemeDetails.Description), DuplicateMessage);
        }

        return OperationResult.Succeeded(scheme);
    }

    /// <summary>
    /// Saves an edit: header values plus the full list of links (added, re-dated or removed). Removing a link that has
    /// taken effect end-dates it; a link that never took effect is deleted, keeping its removal history.
    /// </summary>
    public Task<OperationResult<LeaveScheme>> UpdateAsync(
        int id,
        long version,
        LeaveSchemeDetails details,
        IReadOnlyList<SchemeLinkInput> links,
        CancellationToken cancellationToken) =>
        UpdateAsync(id, version, details, links, ExtrasConfirmation.None, cancellationToken);

    /// <param name="confirmation">The user's confirmation of the previewed impact on employees' additional Leave Types.</param>
    public async Task<OperationResult<LeaveScheme>> UpdateAsync(
        int id,
        long version,
        LeaveSchemeDetails details,
        IReadOnlyList<SchemeLinkInput> links,
        ExtrasConfirmation confirmation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(links);

        var scheme = await repository.GetAsync(id, cancellationToken);
        if (scheme is null)
        {
            return OperationResult.NotFound<LeaveScheme>("The leave scheme no longer exists.");
        }

        if (scheme.Version != version)
        {
            return OperationResult.Conflict<LeaveScheme>(ChangedMessage);
        }

        var today = Today;
        var plan = scheme.Plan(details, links, await LeaveTypePeriodsAsync(cancellationToken), today);
        var errors = plan.Errors.ToList();
        errors.AddRange(await UsageErrorsAsync(plan, links, cancellationToken));
        errors.AddRange(await ConditionOfServiceErrorsAsync(details.ConditionOfServiceId, scheme.ConditionOfServiceId, cancellationToken));
        if (errors.Count == 0 && await repository.DescriptionExistsAsync(plan.Header.Description!, id, cancellationToken))
        {
            errors.Add(new(nameof(LeaveSchemeDetails.Description), DuplicateMessage));
        }

        if (errors.Count > 0)
        {
            return OperationResult.Invalid<LeaveScheme>(errors);
        }

        if (!plan.HasChanges)
        {
            return OperationResult.Succeeded(scheme);
        }

        return await SaveAsync(scheme, plan, SchemeChangeType.Updated, confirmation, cancellationToken);
    }

    public Task<OperationResult<LeaveScheme>> EndAsync(int id, long version, DateOnly? endDate, CancellationToken cancellationToken) =>
        EndAsync(id, version, endDate, ExtrasConfirmation.None, cancellationToken);

    /// <summary>Ends the scheme on <paramref name="endDate"/>; links running later are shortened and future ones deleted.</summary>
    public async Task<OperationResult<LeaveScheme>> EndAsync(
        int id,
        long version,
        DateOnly? endDate,
        ExtrasConfirmation confirmation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        var scheme = await repository.GetAsync(id, cancellationToken);
        if (scheme is null)
        {
            return OperationResult.NotFound<LeaveScheme>("The leave scheme no longer exists.");
        }

        if (scheme.Version != version)
        {
            return OperationResult.Conflict<LeaveScheme>(ChangedMessage);
        }

        if (endDate is not DateOnly end)
        {
            return OperationResult.Invalid<LeaveScheme>(nameof(LeaveSchemeDetails.EndDate), "End Date is required.");
        }

        var plan = scheme.PlanEnd(end, Today);
        var errors = plan.Errors.ToList();
        errors.AddRange(await UsageErrorsAsync(plan, [], cancellationToken));
        if (errors.Count > 0)
        {
            return OperationResult.Invalid<LeaveScheme>(errors);
        }

        return await SaveAsync(scheme, plan, SchemeChangeType.Ended, confirmation, cancellationToken);
    }

    public async Task<IReadOnlyList<SchemeHistoryEntry>?> GetHistoryAsync(int id, CancellationToken cancellationToken)
    {
        var scheme = await repository.GetAsync(id, cancellationToken);
        if (scheme is null)
        {
            return null;
        }

        var headers = await repository.GetHistoryAsync(id, cancellationToken);
        var linkHistory = await repository.GetLinkHistoryAsync(id, cancellationToken);
        var types = (await repository.GetLeaveTypesAsync(cancellationToken)).ToDictionary(type => type.Id, type => type.Description);
        var conditions = (await conditionsOfService.GetAllAsync(cancellationToken)).ToDictionary(item => item.Id, item => item.Name);
        var names = await users.GetDisplayNamesAsync(
            headers.Select(h => h.ChangedBy).Concat(linkHistory.Select(h => h.ChangedBy)),
            cancellationToken);
        return LeaveSchemeHistoryBuilder.Build(headers, linkHistory, scheme.Links.Select(link => link.Id).ToHashSet(), types, conditions, names);
    }

    private async Task<OperationResult<LeaveScheme>> SaveAsync(
        LeaveScheme scheme,
        SchemeEditPlan plan,
        SchemeChangeType headerChangeType,
        ExtrasConfirmation confirmation,
        CancellationToken cancellationToken)
    {
        var today = Today;
        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();

        // Deleted links are captured before removal, while they still carry their Ids and dates.
        var deletedHistory = plan.LinkChanges
            .Where(change => change.Action == SchemeLinkAction.Delete)
            .Select(change => LeaveSchemeLeaveTypeHistory.Capture(change.Link!, SchemeLinkChangeType.Removed, today, userId, now))
            .ToList();

        var previousConditionOfService = scheme.ConditionOfServiceId;
        var previousDates = (scheme.StartDate, scheme.EndDate);
        var changes = scheme.Apply(plan, userId, now);

        // Anything but a description edit can change the entitlement of the scheme's employees.
        var affectsEntitlement = changes.Added.Count + changes.Updated.Count + changes.EndDated.Count + changes.Deleted.Count > 0
            || previousDates != (scheme.StartDate, scheme.EndDate)
            || previousConditionOfService != scheme.ConditionOfServiceId;
        try
        {
            await repository.ExecuteInTransactionAsync(async () =>
            {
                // Scheme validity and links affect employee entitlement: serialise with every other entitlement
                // write and check employee assignments inside the lock (U4).
                await entitlementLock.AcquireAsync(cancellationToken);
                var conflicts = await schemeAssignments.ConflictsAsync(
                    scheme.Id, scheme.StartDate, scheme.EndDate, previousConditionOfService, scheme.ConditionOfServiceId, today, cancellationToken);
                if (conflicts.Count > 0)
                {
                    throw new SchemeAssignmentConflictException(conflicts);
                }

                // Pre-engine safeguard (fail closed) for every employee on the scheme, with or without extras.
                if (affectsEntitlement && await entitlementGate.SchemeRefusalAsync(scheme.Id, cancellationToken) is { } gateRefusal)
                {
                    throw new EntitlementChangeRefusedException(gateRefusal);
                }

                // U3: the new link set decides which additional Leave Types the scheme now supersedes or stops
                // providing. Checked before anything is written; applied after the links have their Ids.
                var extras = await extrasReconciliation.CheckAsync(Facts(scheme), confirmation, cancellationToken);
                if (extras.Refused is { } refused)
                {
                    throw new EntitlementChangeRefusedException(refused);
                }

                if (extras.Impact is { } impact && extras.Problem is { } problem)
                {
                    throw new ExtrasConfirmationRequiredException(impact, problem);
                }

                foreach (var history in deletedHistory)
                {
                    repository.AddLinkHistory(history);
                }

                await repository.SaveChangesAsync(cancellationToken);

                if (changes.HeaderChanged)
                {
                    repository.AddHistory(LeaveSchemeHistory.Capture(scheme, headerChangeType, today, userId, now));
                }

                foreach (var link in changes.Added)
                {
                    repository.AddLinkHistory(LeaveSchemeLeaveTypeHistory.Capture(link, SchemeLinkChangeType.Added, today, userId, now));
                }

                foreach (var link in changes.Updated)
                {
                    repository.AddLinkHistory(LeaveSchemeLeaveTypeHistory.Capture(link, SchemeLinkChangeType.Updated, today, userId, now));
                }

                foreach (var link in changes.EndDated)
                {
                    repository.AddLinkHistory(LeaveSchemeLeaveTypeHistory.Capture(link, SchemeLinkChangeType.Removed, today, userId, now));
                }

                await repository.SaveChangesAsync(cancellationToken);

                if (extras.Impact is { } confirmed)
                {
                    await extrasReconciliation.ApplyAsync(Facts(scheme), confirmation, confirmed.Token, cancellationToken);
                }
            }, cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<LeaveScheme>(ChangedMessage);
        }
        catch (SchemeAssignmentConflictException exception)
        {
            return OperationResult.Invalid<LeaveScheme>(exception.Errors);
        }
        catch (ExtrasConfirmationRequiredException exception)
        {
            return OperationResult.ConfirmationRequired<LeaveScheme>(exception.Impact, exception.Message);
        }
        catch (EntitlementChangeRefusedException exception)
        {
            return OperationResult.Conflict<LeaveScheme>(exception.Message);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<LeaveScheme>(
                "Another leave entitlement change is being saved right now, so this one was not saved. Wait a moment, then try again.");
        }
        catch (UniqueConstraintViolationException exception) when (exception.IsConstraint(UniqueDescriptionIndex))
        {
            return OperationResult.Invalid<LeaveScheme>(nameof(LeaveSchemeDetails.Description), DuplicateMessage);
        }
        catch (UniqueConstraintViolationException exception) when (exception.IsConstraint(UniqueOpenLinkIndex))
        {
            return OperationResult.Conflict<LeaveScheme>(
                "Another user linked the same Leave Type to this scheme at the same time. Reload the scheme and try again.");
        }

        return OperationResult.Succeeded(scheme);
    }

    /// <summary>
    /// Physical deletion is allowed only for a link nothing references. Employee references cannot be checked until
    /// the employee phase; <see cref="ILeaveSchemeUsage"/> then starts reporting them.
    /// </summary>
    private async Task<IReadOnlyList<FieldError>> UsageErrorsAsync(
        SchemeEditPlan plan,
        IReadOnlyList<SchemeLinkInput> inputs,
        CancellationToken cancellationToken)
    {
        var errors = new List<FieldError>();
        foreach (var change in plan.LinkChanges.Where(change => change.Action == SchemeLinkAction.Delete))
        {
            if (await usage.LinkIsReferencedAsync(change.Link!.Id, cancellationToken))
            {
                var index = inputs.ToList().FindIndex(input => input.Id == change.Link.Id);
                errors.Add(new(index >= 0 ? $"Links[{index}]" : "Links",
                    "This Leave Type link cannot be removed before it takes effect because employees already reference it."));
            }
        }

        return errors;
    }

    /// <summary>
    /// The Condition of Service must exist in Payroll_ConditionOfService; a newly chosen one must also be enabled (a
    /// disabled value already saved on the scheme may be kept).
    /// </summary>
    private async Task<IReadOnlyList<FieldError>> ConditionOfServiceErrorsAsync(
        int? conditionOfServiceId,
        int? currentId,
        CancellationToken cancellationToken)
    {
        if (conditionOfServiceId is not int id)
        {
            return [];
        }

        var condition = (await conditionsOfService.GetAllAsync(cancellationToken)).FirstOrDefault(item => item.Id == id);
        return condition is null || (!condition.Enabled && id != currentId)
            ? [new FieldError(nameof(LeaveSchemeDetails.ConditionOfServiceId), "Select a valid Condition of Service.")]
            : [];
    }

    private static IEnumerable<FieldError> LinkShapeErrors(IReadOnlyList<SchemeLinkInput> links) =>
        links.Select((link, index) => (link, index))
            .Where(item => !item.link.Remove && item.link.StartDate is null)
            .Select(item => new FieldError($"Links[{item.index}].StartDate", "Start Date is required."));

    private async Task<IReadOnlyDictionary<int, LeaveTypePeriod>> LeaveTypePeriodsAsync(CancellationToken cancellationToken) =>
        (await repository.GetLeaveTypesAsync(cancellationToken))
            .ToDictionary(type => type.Id, type => new LeaveTypePeriod(type.Id, type.Description, type.StartDate, type.EndDate));

    // The audit columns store whole seconds; truncate so the returned value matches what was persisted.
    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }

    /// <summary>The scheme as it stands in memory (unsaved links have Id 0).</summary>
    private static SchemeFacts Facts(LeaveScheme scheme) => new(
        scheme.Id,
        scheme.Description,
        scheme.ConditionOfServiceId,
        scheme.StartDate,
        scheme.EndDate,
        [.. scheme.Links.Select(link => new SchemeLinkFacts(link.Id, link.LeaveTypeId, link.StartDate, link.EndDate))]);
}

/// <summary>Aborts a scheme save whose impact on additional Leave Types has not been confirmed (or has changed).</summary>
internal sealed class ExtrasConfirmationRequiredException(ExtrasImpact impact, string message) : Exception(message)
{
    public ExtrasImpact Impact { get; } = impact;
}


/// <summary>Aborts a scheme save whose new dates or Condition of Service conflict with employee assignments.</summary>
internal sealed class SchemeAssignmentConflictException : Exception
{
    public SchemeAssignmentConflictException()
    {
        Errors = [];
    }

    public SchemeAssignmentConflictException(string message)
        : base(message)
    {
        Errors = [new FieldError(string.Empty, message)];
    }

    public SchemeAssignmentConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
        Errors = [new FieldError(string.Empty, message)];
    }

    public SchemeAssignmentConflictException(IReadOnlyList<FieldError> errors)
        : base("The scheme change conflicts with employee assignments.")
    {
        Errors = errors;
    }

    public IReadOnlyList<FieldError> Errors { get; }
}
