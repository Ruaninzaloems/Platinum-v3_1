using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Application.Configuration.LeaveTypes;

/// <summary>
/// Leave Type configuration: headers, deduction-priority rules and their history. Every change and its history
/// snapshot are saved in one transaction; the history records the signed-in user and today's date as the effective date.
/// </summary>
public sealed class LeaveTypeService(
    ILeaveTypeRepository repository,
    ILeaveTypeLookups lookups,
    ILeaveTypeUsage usage,
    ILeaveTypeSchemeLinks schemeLinks,
    IUserDirectory users,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    ILeaveTypeExtras typeExtras,
    Employees.IEntitlementLock entitlementLock,
    Employees.EntitlementChangeGate entitlementGate)
{
    // Index names from the CREATE TABLE script; a violation means a concurrent or duplicate write slipped past the checks.
    public const string UniqueTypeDescriptionIndex = "UX_Leave_Type_Description";
    public const string UniqueOpenRulePriorityIndex = "UX_Leave_TypeRule_Priority_Open";
    public const string UniqueOpenRuleDescriptionIndex = "UX_Leave_TypeRule_Description_Open";

    private const string TypeChangedMessage =
        "This leave type was changed by another user after you opened it. Reload it to see their changes, then make your edits again.";

    private const string RuleChangedMessage =
        "This deduction priority was changed or deleted by another user after you opened it. Reload the leave type to see the latest rules.";

    private const string DuplicateTypeMessage = "A leave type with this description already exists.";

    private const string LockMessage =
        "Another leave entitlement change is being saved right now, so this one was not saved. Wait a moment, then try again.";

    public Task<IReadOnlyList<LeaveTypeSummary>> SearchAsync(string? search, CancellationToken cancellationToken) =>
        repository.SearchAsync(string.IsNullOrWhiteSpace(search) ? null : search.Trim(), cancellationToken);

    public Task<LeaveType?> GetAsync(int id, CancellationToken cancellationToken) => repository.GetAsync(id, cancellationToken);

    /// <summary>The balance unit cannot change once balances or transactions exist for the Leave Type.</summary>
    public Task<bool> IsBalanceUnitLockedAsync(int leaveTypeId, CancellationToken cancellationToken) =>
        usage.LeaveTypeHasBalancesOrTransactionsAsync(leaveTypeId, cancellationToken);

    /// <summary>Today in the server's local calendar: the effective date of every change made now.</summary>
    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public async Task<OperationResult<LeaveType>> CreateAsync(LeaveTypeDetails details, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);

        var errors = details.Validate().ToList();
        errors.AddRange(await ValidateLookupsAsync(details, current: null, cancellationToken));
        if (errors.Count == 0 && await repository.DescriptionExistsAsync(details.Description!.Trim(), null, cancellationToken))
        {
            errors.Add(new(nameof(LeaveTypeDetails.Description), DuplicateTypeMessage));
        }

        if (errors.Count > 0)
        {
            return OperationResult.Invalid<LeaveType>(errors);
        }

        var now = UtcNowToTheSecond();
        var leaveType = LeaveType.Create(details, currentUser.UserId, now);
        try
        {
            await repository.ExecuteInTransactionAsync(async () =>
            {
                repository.Add(leaveType);
                await repository.SaveChangesAsync(cancellationToken);
                repository.AddHistory(LeaveTypeHistory.Capture(leaveType, ConfigurationChangeType.Created, Today, currentUser.UserId, now));
                await repository.SaveChangesAsync(cancellationToken);
            }, cancellationToken);
        }
        catch (UniqueConstraintViolationException exception) when (exception.IsConstraint(UniqueTypeDescriptionIndex))
        {
            return OperationResult.Invalid<LeaveType>(nameof(LeaveTypeDetails.Description), DuplicateTypeMessage);
        }

        return OperationResult.Succeeded(leaveType);
    }

    public async Task<OperationResult<LeaveType>> UpdateAsync(
        int id,
        long version,
        LeaveTypeDetails details,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);

        var leaveType = await repository.GetAsync(id, cancellationToken);
        if (leaveType is null)
        {
            return OperationResult.NotFound<LeaveType>("The leave type no longer exists.");
        }

        if (leaveType.Version != version)
        {
            return OperationResult.Conflict<LeaveType>(TypeChangedMessage);
        }

        var errors = details.Validate().ToList();
        errors.AddRange(await ValidateLookupsAsync(details, leaveType, cancellationToken));
        errors.AddRange(leaveType.ValidateAgainstRules(details));
        errors.AddRange(await ValidateAgainstSchemeLinksAsync(id, details, cancellationToken));

        if (details.BalanceUnit is BalanceUnit unit && unit != leaveType.BalanceUnit
            && await usage.LeaveTypeHasBalancesOrTransactionsAsync(id, cancellationToken))
        {
            errors.Add(new(nameof(LeaveTypeDetails.BalanceUnit),
                "Balance Unit cannot be changed because balances or transactions already exist for this leave type."));
        }

        if (errors.Count == 0 && await repository.DescriptionExistsAsync(details.Description!.Trim(), id, cancellationToken))
        {
            errors.Add(new(nameof(LeaveTypeDetails.Description), DuplicateTypeMessage));
        }

        if (errors.Count > 0)
        {
            return OperationResult.Invalid<LeaveType>(errors);
        }

        var now = UtcNowToTheSecond();
        var before = leaveType.Details;
        if (!leaveType.Update(details, currentUser.UserId, now))
        {
            return OperationResult.Succeeded(leaveType);
        }

        // Validity dates and gender decide who is entitled; the cycle settings decide where employees' existing balances
        // sit in their leave cycles. Other settings only steer future accrual runs and new transactions.
        var after = leaveType.Details;
        var affectsEntitlement = after.StartDate != before.StartDate
            || after.EndDate != before.EndDate
            || after.ApplicableGenderId != before.ApplicableGenderId
            || after.CycleStartBasis != before.CycleStartBasis
            || after.CycleStartDate != before.CycleStartDate
            || after.CycleLengthMonths != before.CycleLengthMonths;

        try
        {
            await repository.ExecuteInTransactionAsync(async () =>
            {
                // Dates and gender decide where employees' additional Leave Types are valid: serialise with every other
                // entitlement write and check them inside the lock.
                await entitlementLock.AcquireAsync(cancellationToken);
                var conflicts = await typeExtras.ConflictsAsync(id, leaveType.StartDate, leaveType.EndDate, leaveType.ApplicableGenderId, cancellationToken);
                if (conflicts.Count > 0)
                {
                    throw new LeaveTypeExtrasConflictException(conflicts);
                }

                if (affectsEntitlement)
                {
                    await RefuseIfGatedAsync(id, cancellationToken);
                }

                await repository.SaveChangesAsync(cancellationToken);
                repository.AddHistory(LeaveTypeHistory.Capture(leaveType, ConfigurationChangeType.Updated, Today, currentUser.UserId, now));
                await repository.SaveChangesAsync(cancellationToken);
            }, cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<LeaveType>(TypeChangedMessage);
        }
        catch (LeaveTypeExtrasConflictException exception)
        {
            return OperationResult.Invalid<LeaveType>(exception.Errors);
        }
        catch (Employees.EntitlementChangeRefusedException exception)
        {
            return OperationResult.Conflict<LeaveType>(exception.Message);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<LeaveType>(LockMessage);
        }
        catch (UniqueConstraintViolationException exception) when (exception.IsConstraint(UniqueTypeDescriptionIndex))
        {
            return OperationResult.Invalid<LeaveType>(nameof(LeaveTypeDetails.Description), DuplicateTypeMessage);
        }

        return OperationResult.Succeeded(leaveType);
    }

    /// <summary>Adds a rule with the next deduction priority; returns the updated Leave Type.</summary>
    public async Task<OperationResult<LeaveType>> AddRuleAsync(
        int leaveTypeId,
        LeaveTypeRuleDetails details,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);

        var leaveType = await repository.GetAsync(leaveTypeId, cancellationToken);
        if (leaveType is null)
        {
            return OperationResult.NotFound<LeaveType>("The leave type no longer exists.");
        }

        var errors = details.Validate().ToList();
        errors.AddRange(leaveType.ValidateRule(details, existing: null));
        errors.AddRange(await ValidateSalaryHeadsAsync(details, existing: null, cancellationToken));
        if (errors.Count > 0)
        {
            return OperationResult.Invalid<LeaveType>(errors);
        }

        var now = UtcNowToTheSecond();
        var rule = leaveType.AddRule(details, currentUser.UserId, now);
        return await SaveRuleChangeAsync(leaveType, rule, ConfigurationChangeType.Created, now, cancellationToken);
    }

    public async Task<OperationResult<LeaveType>> UpdateRuleAsync(
        int leaveTypeId,
        int ruleId,
        long version,
        LeaveTypeRuleDetails details,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);

        var leaveType = await repository.GetAsync(leaveTypeId, cancellationToken);
        var rule = leaveType?.FindRule(ruleId);
        if (leaveType is null || rule is null)
        {
            return OperationResult.Conflict<LeaveType>(RuleChangedMessage);
        }

        if (rule.Version != version)
        {
            return OperationResult.Conflict<LeaveType>(RuleChangedMessage);
        }

        var errors = details.Validate().ToList();
        errors.AddRange(leaveType.ValidateRule(details, rule));
        errors.AddRange(await ValidateSalaryHeadsAsync(details, rule, cancellationToken));
        if (errors.Count > 0)
        {
            return OperationResult.Invalid<LeaveType>(errors);
        }

        var now = UtcNowToTheSecond();
        if (!leaveType.UpdateRule(rule, details, currentUser.UserId, now))
        {
            return OperationResult.Succeeded(leaveType);
        }

        return await SaveRuleChangeAsync(leaveType, rule, ConfigurationChangeType.Updated, now, cancellationToken);
    }

    /// <summary>Deletes a rule that no balance or transaction references, keeping its history.</summary>
    public async Task<OperationResult<LeaveType>> DeleteRuleAsync(
        int leaveTypeId,
        int ruleId,
        long version,
        CancellationToken cancellationToken)
    {
        var leaveType = await repository.GetAsync(leaveTypeId, cancellationToken);
        var rule = leaveType?.FindRule(ruleId);
        if (leaveType is null || rule is null || rule.Version != version)
        {
            return OperationResult.Conflict<LeaveType>(RuleChangedMessage);
        }

        if (await usage.RuleHasBalancesOrTransactionsAsync(ruleId, cancellationToken))
        {
            return OperationResult.Invalid<LeaveType>(string.Empty,
                $"Deduction Priority {rule.DeductionPriority} cannot be deleted because employee leave balances or leave transactions are linked to it.");
        }

        var now = UtcNowToTheSecond();
        try
        {
            await repository.ExecuteInTransactionAsync(async () =>
            {
                // Not gated by employees' V2 leave: a rule with balances or transactions cannot be deleted (checked above).
                await entitlementLock.AcquireAsync(cancellationToken);
                repository.AddRuleHistory(LeaveTypeRuleHistory.Capture(
                    rule, leaveType.BalanceUnit, ConfigurationChangeType.Deleted, Today, currentUser.UserId, now));
                leaveType.RemoveRule(rule);
                await repository.SaveChangesAsync(cancellationToken);
            }, cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<LeaveType>(RuleChangedMessage);
        }
        catch (Employees.EntitlementChangeRefusedException exception)
        {
            return OperationResult.Conflict<LeaveType>(exception.Message);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<LeaveType>(LockMessage);
        }

        return OperationResult.Succeeded(leaveType);
    }

    public async Task<IReadOnlyList<HistoryEntry>?> GetHistoryAsync(int leaveTypeId, CancellationToken cancellationToken)
    {
        if (await repository.GetAsync(leaveTypeId, cancellationToken) is null)
        {
            return null;
        }

        var snapshots = await repository.GetHistoryAsync(leaveTypeId, cancellationToken);
        var classifications = (await lookups.GetLeaveClassificationsAsync(cancellationToken)).ToDictionary(item => item.Id, item => item.Name);
        var genders = (await lookups.GetGendersAsync(cancellationToken)).ToDictionary(item => item.Id, item => item.Name);
        var names = await users.GetDisplayNamesAsync(snapshots.Select(s => s.ChangedBy), cancellationToken);
        return LeaveTypeHistoryBuilder.ForLeaveType(snapshots, classifications, genders, names);
    }

    public async Task<IReadOnlyList<HistoryEntry>?> GetRuleHistoryAsync(int leaveTypeId, CancellationToken cancellationToken)
    {
        if (await repository.GetAsync(leaveTypeId, cancellationToken) is null)
        {
            return null;
        }

        var snapshots = await repository.GetRuleHistoryAsync(leaveTypeId, cancellationToken);
        var names = await users.GetDisplayNamesAsync(snapshots.Select(s => s.ChangedBy), cancellationToken);
        var salaryHeads = snapshots.Any(s => s.SalaryHeadIds is not null)
            ? (await lookups.GetSalaryHeadsAsync(cancellationToken)).ToDictionary(head => head.Id, head => head.Name)
            : null;
        return LeaveTypeHistoryBuilder.ForRules(snapshots, names, salaryHeads);
    }

    private async Task<OperationResult<LeaveType>> SaveRuleChangeAsync(
        LeaveType leaveType,
        LeaveTypeRule rule,
        ConfigurationChangeType changeType,
        DateTime now,
        CancellationToken cancellationToken)
    {
        try
        {
            await repository.ExecuteInTransactionAsync(async () =>
            {
                // Not gated by employees' V2 leave: rule values steer future accrual runs only, and a run uses the values
                // in force when it runs; posted balances are never recalculated (docs/leave-accrual-design.md B12).
                await entitlementLock.AcquireAsync(cancellationToken);
                await repository.SaveChangesAsync(cancellationToken);
                repository.AddRuleHistory(LeaveTypeRuleHistory.Capture(
                    rule, leaveType.BalanceUnit, changeType, Today, currentUser.UserId, now));
                await repository.SaveChangesAsync(cancellationToken);
            }, cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<LeaveType>(RuleChangedMessage);
        }
        catch (Employees.EntitlementChangeRefusedException exception)
        {
            return OperationResult.Conflict<LeaveType>(exception.Message);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<LeaveType>(LockMessage);
        }
        catch (UniqueConstraintViolationException exception) when (exception.IsConstraint(UniqueOpenRulePriorityIndex))
        {
            return OperationResult.Conflict<LeaveType>(
                "Another user changed the deduction priorities of this leave type at the same time. Reload the leave type and try again.");
        }
        catch (UniqueConstraintViolationException exception) when (exception.IsConstraint(UniqueOpenRuleDescriptionIndex))
        {
            return OperationResult.Invalid<LeaveType>(nameof(LeaveTypeRuleDetails.Description),
                "Another open-ended deduction priority of this Leave Type already has this description.");
        }

        return OperationResult.Succeeded(leaveType);
    }

    /// <summary>
    /// Each salary head counted as worked must be an EMS earnings head; a newly chosen one must also be enabled (a head
    /// disabled in payroll after it was saved on the rule may be kept).
    /// </summary>
    private async Task<IReadOnlyList<FieldError>> ValidateSalaryHeadsAsync(
        LeaveTypeRuleDetails details,
        LeaveTypeRule? existing,
        CancellationToken cancellationToken)
    {
        if (details.SalaryHeads.Count == 0)
        {
            return [];
        }

        var heads = (await lookups.GetSalaryHeadsAsync(cancellationToken)).ToDictionary(head => head.Id);
        var saved = existing?.SalaryHeadIds ?? [];
        var problems = details.SalaryHeads
            .Where(id => !heads.TryGetValue(id, out var head) || (!head.Enabled && !saved.Contains(id)))
            .Select(id => heads.TryGetValue(id, out var head) ? $"{head.Name} is disabled in payroll" : $"salary head {id} is not an earnings salary head")
            .ToList();
        return problems.Count == 0
            ? []
            : [new(nameof(LeaveTypeRuleDetails.SalaryHeadIds), $"Salary heads counted as worked: {string.Join("; ", problems)}.")];
    }

    /// <summary>
    /// Classification and gender must exist; a newly chosen one must also be enabled (a disabled value already saved
    /// on the record may be kept).
    /// </summary>
    private async Task<IReadOnlyList<FieldError>> ValidateLookupsAsync(
        LeaveTypeDetails details,
        LeaveType? current,
        CancellationToken cancellationToken)
    {
        var errors = new List<FieldError>();
        if (details.LeaveClassificationId is int classificationId)
        {
            var classifications = await lookups.GetLeaveClassificationsAsync(cancellationToken);
            if (!IsSelectable(classifications, classificationId, current?.LeaveClassificationId))
            {
                errors.Add(new(nameof(LeaveTypeDetails.LeaveClassificationId), "Select a valid Leave Classification."));
            }
        }

        if (details.ApplicableGenderId is int genderId)
        {
            var genders = await lookups.GetGendersAsync(cancellationToken);
            if (!IsSelectable(genders, genderId, current?.ApplicableGenderId))
            {
                errors.Add(new(nameof(LeaveTypeDetails.ApplicableGenderId), "Select a valid Applicable Gender."));
            }
        }

        return errors;
    }

    /// <summary>Shortening a Leave Type must keep every scheme link that uses it inside the new dates.</summary>
    private async Task<IReadOnlyList<FieldError>> ValidateAgainstSchemeLinksAsync(
        int leaveTypeId,
        LeaveTypeDetails details,
        CancellationToken cancellationToken)
    {
        var errors = new List<FieldError>();
        if (details.StartDate is not DateOnly start)
        {
            return errors;
        }

        var end = details.EndDate ?? ValueRules.OpenEndDate;
        foreach (var link in await schemeLinks.GetLinksAsync(leaveTypeId, cancellationToken))
        {
            var period = link.EndDate == ValueRules.OpenEndDate
                ? $"from {LeaveTypeLabels.Date(link.StartDate)} (open-ended)"
                : $"{LeaveTypeLabels.Date(link.StartDate)} to {LeaveTypeLabels.Date(link.EndDate)}";
            if (link.StartDate < start)
            {
                errors.Add(new(nameof(LeaveTypeDetails.StartDate),
                    $"Start Date cannot be after {LeaveTypeLabels.Date(link.StartDate)}: leave scheme \"{link.SchemeDescription}\" includes this leave type {period}."));
            }

            if (link.EndDate > end)
            {
                errors.Add(new(nameof(LeaveTypeDetails.EndDate),
                    $"End Date cannot be before the end of leave scheme \"{link.SchemeDescription}\", which includes this leave type {period}. Shorten that scheme link first."));
            }
        }

        return errors;
    }

    /// <summary>Pre-engine safeguard (fail closed) for every employee who has this Leave Type, via a scheme or as an extra.</summary>
    private async Task RefuseIfGatedAsync(int leaveTypeId, CancellationToken cancellationToken)
    {
        if (await entitlementGate.LeaveTypeRefusalAsync(leaveTypeId, cancellationToken) is { } refusal)
        {
            throw new Employees.EntitlementChangeRefusedException(refusal);
        }
    }

    private static bool IsSelectable(IReadOnlyList<LookupItem> items, int id, int? currentId) =>
        items.Any(item => item.Id == id && (item.Enabled || item.Id == currentId));

    // The audit columns store whole seconds; truncate so the returned value matches what was persisted.
    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}

/// <summary>Aborts a Leave Type save that would invalidate employees' additional Leave Types.</summary>
internal sealed class LeaveTypeExtrasConflictException(IReadOnlyList<FieldError> errors)
    : Exception("The leave type change conflicts with employees' additional Leave Types.")
{
    public IReadOnlyList<FieldError> Errors { get; } = errors;
}
