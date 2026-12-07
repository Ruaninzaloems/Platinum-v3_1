using System.Globalization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.SchemeChanges;

namespace Platinum.Leave.Application.SchemeChanges;

/// <summary>Everything the checks found for one employee and proposed change.</summary>
/// <param name="Employee">The employee (null when they do not exist).</param>
/// <param name="From">The Active assignment covering the effective date that the change replaces.</param>
/// <param name="Groups">The employee's Leave Types grouped at the effective date.</param>
/// <param name="Decisions">The decisions to store (HR's valid choices, otherwise the defaults).</param>
/// <param name="Blocking">Lodged leave on ending types dated on or after the effective date (blocks submit and approval).</param>
public sealed record SchemeChangeEvaluation(
    EmployeeLeaveData Data,
    EmployeeRecord? Employee,
    EmployeeLeaveAssignment? From,
    SchemeFacts? ToScheme,
    IReadOnlyList<SchemeChangeTypeImpact> Groups,
    IReadOnlyList<SchemeChangeDecision> Decisions,
    IReadOnlyList<BlockingTransaction> Blocking,
    IReadOnlyList<FieldError> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// The scheme change rules of employment-change design §4.1, run at save, at submit and again at final approval:
/// <list type="bullet">
/// <item>Effective date: on or after the Leave Start Date; after the start of the assignment it replaces (an Active
/// assignment must cover the effective date); on or before the employment end date; after the last processed accrual
/// period of the employee (E1); not in a financial year closed for leave processing.</item>
/// <item>Target: a different scheme (or Not Entitled), valid for the rest of the replaced assignment, for the employee's
/// current Condition of Service (the assignment rules).</item>
/// <item>Decisions: every ending type gets Transfer (to a type of the new entitlement with the same balance unit),
/// Forfeit or Encash; new types may get a cycle start date on or after the effective date.</item>
/// <item>Additional Leave Types keep their scheme coverage (Not Entitled removes it: they must be ended first).</item>
/// <item>Lodged leave on an ending type dated on or after the effective date blocks submission (listed).</item>
/// </list>
/// </summary>
public sealed class SchemeChangeChecks(
    ISchemeChangeRepository changes,
    IEmployeeLeaveDataReader reader,
    ILeaveTypeRepository leaveTypes,
    ILeaveSetupRepository setup,
    IConditionOfServiceLookup conditionsOfService,
    FinancialYearGuard financialYear,
    TimeProvider timeProvider)
{
    public async Task<SchemeChangeEvaluation> EvaluateAsync(
        int employeeId,
        SchemeChangeDetails details,
        int? changeId,
        bool includeBlocking,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var data = await reader.LoadForEmployeeAsync(employeeId, cancellationToken);
        var employee = data.Employees.Count > 0 ? data.Employees[0] : null;
        var errors = details.Validate().ToList();
        if (employee is null)
        {
            return new(data, null, null, null, [], [], [], [new(string.Empty, "The employee no longer exists.")]);
        }

        if (details.EffectiveDate is not DateOnly effective || details.ToAssignmentType is not AssignmentType toType)
        {
            // Nothing proposed yet: report the assignment in force today, which a change would replace.
            var today = DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);
            var current = data.Assignments.FirstOrDefault(a => a.Status == AssignmentStatus.Active && a.Covers(details.EffectiveDate ?? today));
            return new(data, employee, current, null, [], [], [], errors);
        }

        // The open change rule (the database also enforces it).
        if (await changes.GetOpenAsync(employeeId, cancellationToken) is { } open && open.Id != changeId)
        {
            errors.Add(new(string.Empty, $"{employee.FullName} already has an open scheme change ({open.DocumentNumber}). Submit, finish or cancel it first."));
        }

        var leaveSetup = await setup.GetAsync(cancellationToken);
        if (leaveSetup?.LeaveStartDate is not DateOnly leaveStart)
        {
            errors.Add(new(string.Empty, "Set the Leave Start Date in Leave Setup first."));
        }
        else if (effective < leaveStart)
        {
            errors.Add(new(nameof(SchemeChangeDetails.EffectiveDate), $"The effective date cannot be before the Leave Start Date ({Date(leaveStart)})."));
        }

        var active = data.Assignments.Where(a => a.Status == AssignmentStatus.Active).ToList();
        var from = active.FirstOrDefault(a => a.Covers(effective));
        if (from is null)
        {
            errors.Add(new(nameof(SchemeChangeDetails.EffectiveDate),
                $"{employee.FullName} has no scheme or Not Entitled assignment on {Date(effective)}, so there is nothing to change. Add an assignment on Employee Leave Schemes instead."));
        }
        else if (effective <= from.StartDate)
        {
            errors.Add(new(nameof(SchemeChangeDetails.EffectiveDate),
                $"The effective date must be after the start of the current assignment ({Date(from.StartDate)}). To correct an assignment from its first day, edit it on Employee Leave Schemes."));
        }

        if (employee.EndDate is DateOnly end && effective > end)
        {
            errors.Add(new(nameof(SchemeChangeDetails.EffectiveDate), $"The effective date cannot be after the employment end date ({Date(end)})."));
        }

        if (await changes.GetLastAccruedPeriodEndAsync(employeeId, cancellationToken) is DateOnly accrued && effective <= accrued)
        {
            errors.Add(new(nameof(SchemeChangeDetails.EffectiveDate),
                $"Leave has already been accrued for {employee.FullName} up to {Date(accrued)}, so the effective date must be after it."));
        }

        if (await financialYear.EarliestOpenDateAsync(cancellationToken) is DateOnly openFrom && effective < openFrom)
        {
            errors.Add(new(nameof(SchemeChangeDetails.EffectiveDate), $"{FinancialYearLock.Message} The effective date must be on or after {Date(openFrom)}."));
        }

        var schemes = data.Schemes.ToDictionary(s => s.Id);
        var toScheme = details.ToLeaveSchemeId is int toSchemeId ? schemes.GetValueOrDefault(toSchemeId) : null;
        if (from is not null)
        {
            if (from.AssignmentType == toType && from.LeaveSchemeId == details.ToLeaveSchemeId)
            {
                errors.Add(new(nameof(SchemeChangeDetails.ToLeaveSchemeId), toType == AssignmentType.NotEntitled
                    ? $"{employee.FullName} is already Not Entitled on {Date(effective)}."
                    : $"{employee.FullName} is already on {toScheme?.Description ?? "this scheme"} on {Date(effective)}."));
            }

            // The new assignment runs from the effective date to the end of the one it replaces.
            var proposed = new AssignmentDetails(toType, details.ToLeaveSchemeId, effective,
                from.EndDate == AssignmentDetails.OpenEnd ? null : from.EndDate, details.TrimmedReason);
            var conditions = (await conditionsOfService.GetAllAsync(cancellationToken)).ToDictionary(c => c.Id, c => c.Name);
            errors.AddRange(AssignmentRules.Validate(proposed, employee.Facts, active.Where(a => a.Id != from.Id), toScheme,
                    leaveSetup?.LeaveStartDate, conditions)
                .Select(e => e with { Field = e.Field == nameof(AssignmentDetails.LeaveSchemeId) ? nameof(SchemeChangeDetails.ToLeaveSchemeId) : nameof(SchemeChangeDetails.EffectiveDate) }));

            var after = active.Where(a => a.Id != from.Id).Append(Ended(from, effective)).ToList();
            if (toType == AssignmentType.Scheme)
            {
                after.Add(EmployeeLeaveAssignment.Create(employeeId, proposed, 0, DateTime.UnixEpoch));
            }

            var names = data.LeaveTypes.ToDictionary(t => t.Id, t => t.Description);
            var uncovered = ExtraReconciliation.WithoutSchemeAssignment(after, data.Extras, names);
            if (uncovered.Count > 0)
            {
                errors.Add(new(string.Empty,
                    $"Not Entitled would leave additional Leave Types without a scheme: {string.Join("; ", uncovered)}. End or cancel them on Employee Leave Schemes first."));
            }
        }

        if (from is null || errors.Any(e => e.Field == nameof(SchemeChangeDetails.ToLeaveSchemeId)))
        {
            return new(data, employee, from, toScheme, [], [], [], errors);
        }

        var groups = await GroupAsync(data, employee, from, toType, toScheme, effective, cancellationToken);
        var (decisions, decisionErrors) = SchemeChangeGroups.Resolve(groups, details.Decisions ?? [], effective);
        errors.AddRange(decisionErrors);

        IReadOnlyList<BlockingTransaction> blocking = [];
        var ending = groups.Where(g => g.Group == SchemeChangeTypeGroup.Ending).Select(g => g.LeaveType.Id).ToList();
        if (includeBlocking && ending.Count > 0)
        {
            blocking = await changes.GetTransactionsFromAsync(employeeId, ending, effective, cancellationToken);
            if (blocking.Count > 0)
            {
                var names = groups.ToDictionary(g => g.LeaveType.Id, g => g.LeaveType.Description);
                errors.Add(new(string.Empty,
                    $"Leave of Leave Types that end on {Date(effective)} is captured on or after that date: " +
                    string.Join("; ", blocking.Select(b => $"{b.DocumentNumber} {names.GetValueOrDefault(b.LeaveTypeId)} {Period(b.StartDate, b.EndDate)}")) +
                    ". Cancel it, or capture it again on a Leave Type of the new scheme, before submitting."));
            }
        }

        return new(data, employee, from, toScheme, groups, decisions, blocking, errors);
    }

    /// <summary>
    /// The employee's Leave Types at the effective date: the old entitlement on the day before (the replaced scheme's
    /// links and Active additional Leave Types), the new one on the effective date (the new scheme's links and the
    /// additional Leave Types, Active or Superseded, which carry on), for the employee's gender.
    /// </summary>
    private async Task<IReadOnlyList<SchemeChangeTypeImpact>> GroupAsync(
        EmployeeLeaveData data,
        EmployeeRecord employee,
        EmployeeLeaveAssignment from,
        AssignmentType toType,
        SchemeFacts? toScheme,
        DateOnly effective,
        CancellationToken cancellationToken)
    {
        var schemes = data.Schemes.ToDictionary(s => s.Id);
        var dayBefore = effective.AddDays(-1);
        var oldIds = LeaveEntitlement.Periods([from], data.Extras, schemes)
            .Where(p => p.StartDate <= dayBefore && dayBefore <= p.EndDate)
            .Select(p => p.LeaveTypeId);
        var newIds = toType == AssignmentType.Scheme && toScheme is not null
            ? toScheme.Links.Where(l => l.StartDate <= effective && effective <= l.EndDate).Select(l => l.LeaveTypeId)
            : [];
        newIds = newIds.Concat(data.Extras
            .Where(x => x.Status is AssignmentStatus.Active or AssignmentStatus.Superseded && x.StartDate <= effective && effective <= x.EndDate)
            .Select(x => x.LeaveTypeId));

        var facts = data.LeaveTypes.ToDictionary(t => t.Id);
        bool Applies(int id) => facts.TryGetValue(id, out var type) && (type.ApplicableGenderId is null || type.ApplicableGenderId == employee.GenderId);
        var oldTypes = await LoadAsync(oldIds.Distinct().Where(Applies), cancellationToken);
        var newTypes = await LoadAsync(newIds.Distinct().Where(Applies), cancellationToken);
        return SchemeChangeGroups.Group(oldTypes, newTypes);
    }

    private async Task<List<LeaveType>> LoadAsync(IEnumerable<int> ids, CancellationToken cancellationToken)
    {
        var types = new List<LeaveType>();
        foreach (var id in ids)
        {
            if (await leaveTypes.GetAsync(id, cancellationToken) is { } type)
            {
                types.Add(type);
            }
        }

        return types;
    }

    /// <summary>The replaced assignment as it will be after approval: ended the day before the effective date.</summary>
    public static EmployeeLeaveAssignment Ended(EmployeeLeaveAssignment from, DateOnly effective)
    {
        ArgumentNullException.ThrowIfNull(from);
        return from.WithChanges(
            new AssignmentDetails(from.AssignmentType, from.LeaveSchemeId, from.StartDate, effective.AddDays(-1), from.Reason),
            from.ModifiedBy ?? from.CreatedBy,
            from.ModifiedDate ?? from.CreatedDate);
    }

    public static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string Period(DateOnly start, DateOnly end) => start == end ? Date(start) : $"{Date(start)} – {Date(end)}";
}
