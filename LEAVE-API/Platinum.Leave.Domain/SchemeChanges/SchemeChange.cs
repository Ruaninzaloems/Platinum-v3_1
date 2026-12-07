using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Domain.SchemeChanges;

/// <summary>dbo.Leave_SchemeChangeHistory.ChangeType (docs/database/25-leave-scheme-changes.sql).</summary>
public enum SchemeChangeChangeType : byte
{
    Created = 1,
    Updated = 2,
    Submitted = 3,
    Approved = 4,
    Declined = 5,
    Cancelled = 6,
}

/// <summary>HR's decision for one ending or new Leave Type, as entered on the draft.</summary>
/// <param name="Action">Ending types: Transfer, Forfeit or Encash; null means the default (E3).</param>
/// <param name="TargetLeaveTypeId">Transfer only: the Leave Type of the new scheme that receives the balance.</param>
/// <param name="CycleStartDate">New types only, optional: the first day of its cycles (defaults to the effective date).</param>
public sealed record SchemeChangeDecisionInput(int LeaveTypeId, SchemeChangeAction? Action, int? TargetLeaveTypeId, DateOnly? CycleStartDate);

/// <summary>User-entered values of a scheme change draft.</summary>
public sealed record SchemeChangeDetails(
    AssignmentType? ToAssignmentType,
    int? ToLeaveSchemeId,
    DateOnly? EffectiveDate,
    string? Reason,
    IReadOnlyList<SchemeChangeDecisionInput>? Decisions)
{
    public const int ReasonMaxLength = 500;

    public string? TrimmedReason => string.IsNullOrWhiteSpace(Reason) ? null : Reason.Trim();

    /// <summary>Checks the values on their own; employee, scheme, group and posting checks are made by the service.</summary>
    public IReadOnlyList<FieldError> Validate()
    {
        var errors = new List<FieldError>();
        if (ToAssignmentType is not AssignmentType type || !Enum.IsDefined(type))
        {
            errors.Add(new(nameof(ToAssignmentType), "Choose the new scheme or Not Entitled."));
        }
        else if (type == AssignmentType.Scheme && ToLeaveSchemeId is null)
        {
            errors.Add(new(nameof(ToLeaveSchemeId), "New Leave Scheme is required."));
        }
        else if (type == AssignmentType.NotEntitled && ToLeaveSchemeId is not null)
        {
            errors.Add(new(nameof(ToLeaveSchemeId), "Not Entitled has no scheme."));
        }

        if (EffectiveDate is null)
        {
            errors.Add(new(nameof(EffectiveDate), "Effective Date is required."));
        }

        if (TrimmedReason is null)
        {
            errors.Add(new(nameof(Reason), "A reason is required."));
        }
        else if (TrimmedReason.Length > ReasonMaxLength)
        {
            errors.Add(new(nameof(Reason), $"Reason cannot be longer than {ReasonMaxLength} characters."));
        }

        foreach (var decision in Decisions ?? [])
        {
            if (decision.Action is SchemeChangeAction action && !Enum.IsDefined(action))
            {
                errors.Add(new(nameof(Decisions), "Choose Transfer, Forfeit or Encash."));
            }
        }

        if ((Decisions ?? []).GroupBy(d => d.LeaveTypeId).Any(g => g.Count() > 1))
        {
            errors.Add(new(nameof(Decisions), "Each Leave Type can have only one decision."));
        }

        return errors;
    }
}

/// <summary>
/// A scheme change document (dbo.Leave_SchemeChange, SC-{Id}; employment-change design §4): moves an employee from the
/// assignment covering the effective date (<see cref="FromAssignmentId"/>) to another scheme or to Not Entitled from
/// <see cref="EffectiveDate"/>. Lifecycle Draft → Submitted → Approved (posted) or Declined; drafts and pending changes
/// are cancelled by their capturer. An approved change is never cancelled: a new change undoes it. Immutable copies, as
/// for adjustments; the repository updates a row only while it still has the version read.
/// </summary>
public sealed class SchemeChange
{
    private List<SchemeChangeDecision> decisions = [];

    private SchemeChange()
    {
    }

    public int Id { get; private set; }

    public int EmployeeId { get; private set; }

    /// <summary>dbo.Leave_EmployeeAssignment.Id being replaced (it ends the day before the effective date at approval).</summary>
    public int FromAssignmentId { get; private set; }

    public AssignmentType ToAssignmentType { get; private set; }

    /// <summary>dbo.Leave_Scheme.Id; null for Not Entitled.</summary>
    public int? ToLeaveSchemeId { get; private set; }

    /// <summary>The first day of the new assignment.</summary>
    public DateOnly EffectiveDate { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public LeaveRequestStatus Status { get; private set; }

    /// <summary>The assignment added from the effective date at approval.</summary>
    public int? NewAssignmentId { get; private set; }

    public int? SubmittedBy { get; private set; }

    public DateTime? SubmittedDate { get; private set; }

    public int? DecisionBy { get; private set; }

    public DateTime? DecisionDate { get; private set; }

    public string? DecisionReason { get; private set; }

    public int? CancelledBy { get; private set; }

    public DateTime? CancelledDate { get; private set; }

    public string? CancellationReason { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    /// <summary>The decisions per ending and new Leave Type (dbo.Leave_SchemeChangeType).</summary>
    public IReadOnlyList<SchemeChangeDecision> Decisions => decisions;

    public long Version => AuditStamp.Version(CreatedDate, ModifiedDate);

    public bool IsDraft => Status == LeaveRequestStatus.Draft;

    /// <summary>Draft or Submitted: only one may exist per employee.</summary>
    public bool IsOpen => Status is LeaveRequestStatus.Draft or LeaveRequestStatus.Submitted;

    public string DocumentNumber => $"SC-{Id}";

    /// <summary>The day the replaced assignment ends and the closing balances are taken.</summary>
    public DateOnly LastDayOfOldAssignment => EffectiveDate.AddDays(-1);

    public static SchemeChange CreateDraft(
        int employeeId,
        int fromAssignmentId,
        SchemeChangeDetails details,
        IReadOnlyList<SchemeChangeDecision> resolvedDecisions,
        int userId,
        DateTime now)
    {
        var change = new SchemeChange
        {
            EmployeeId = employeeId,
            FromAssignmentId = fromAssignmentId,
            Status = LeaveRequestStatus.Draft,
            CreatedBy = userId,
            CreatedDate = now,
        };
        change.Apply(details, resolvedDecisions);
        return change;
    }

    /// <summary>A copy of this draft with new values (the replaced assignment may change with the effective date).</summary>
    public SchemeChange WithDraftChanges(int fromAssignmentId, SchemeChangeDetails details, IReadOnlyList<SchemeChangeDecision> resolvedDecisions, int userId, DateTime now)
    {
        if (!IsDraft)
        {
            throw new InvalidOperationException("Only a draft scheme change can be edited.");
        }

        var copy = Copy(userId, now);
        copy.FromAssignmentId = fromAssignmentId;
        copy.Apply(details, resolvedDecisions);
        return copy;
    }

    /// <summary>A copy with the decisions recalculated (at submit or final approval); the values are unchanged.</summary>
    public SchemeChange WithDecisions(IReadOnlyList<SchemeChangeDecision> resolvedDecisions, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(resolvedDecisions);
        var copy = Copy(userId, now);
        copy.decisions = [.. resolvedDecisions];
        return copy;
    }

    public SchemeChange Submitted(int userId, DateTime now)
    {
        if (!IsDraft)
        {
            throw new InvalidOperationException("Only a draft can be submitted.");
        }

        var copy = Copy(userId, now);
        copy.Status = LeaveRequestStatus.Submitted;
        copy.SubmittedBy = userId;
        copy.SubmittedDate = copy.ModifiedDate;
        return copy;
    }

    /// <summary>
    /// The approved copy, with the assignment added from the effective date. <paramref name="decisionBy"/> is the approver
    /// whose action completed the approval, or null when it was approved automatically.
    /// </summary>
    public SchemeChange ApprovedByWorkflow(int newAssignmentId, int? decisionBy, int userId, DateTime now)
    {
        RequireSubmitted();
        var copy = Copy(userId, now);
        copy.Status = LeaveRequestStatus.Approved;
        copy.NewAssignmentId = newAssignmentId;
        copy.DecisionBy = decisionBy;
        copy.DecisionDate = copy.ModifiedDate;
        return copy;
    }

    public SchemeChange DeclinedByWorkflow(string reason, int userId, DateTime now)
    {
        RequireSubmitted();
        var copy = Copy(userId, now);
        copy.Status = LeaveRequestStatus.Declined;
        copy.DecisionBy = userId;
        copy.DecisionDate = copy.ModifiedDate;
        copy.DecisionReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        return copy;
    }

    /// <summary>A cancelled copy of a draft or pending change. An approved change is never cancelled.</summary>
    public SchemeChange Cancelled(string reason, int userId, DateTime now)
    {
        if (!IsOpen)
        {
            throw new InvalidOperationException("Only a draft or pending scheme change can be cancelled; an approved one is undone with a new scheme change.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var copy = Copy(userId, now);
        copy.Status = LeaveRequestStatus.Cancelled;
        copy.CancelledBy = userId;
        copy.CancelledDate = copy.ModifiedDate;
        copy.CancellationReason = reason.Trim();
        return copy;
    }

    /// <summary>The values as a details record (for re-validation at submit and approval).</summary>
    public SchemeChangeDetails Details => new(
        ToAssignmentType,
        ToLeaveSchemeId,
        EffectiveDate,
        Reason,
        [.. decisions.Select(d => new SchemeChangeDecisionInput(d.LeaveTypeId, d.Action, d.TargetLeaveTypeId, d.CycleStartDate))]);

    /// <summary>Loads the decision rows read with the document (persistence only).</summary>
    public void UseDecisions(IEnumerable<SchemeChangeDecision> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        decisions = [.. rows];
    }

    private void RequireSubmitted()
    {
        if (Status != LeaveRequestStatus.Submitted)
        {
            throw new InvalidOperationException("Only a submitted scheme change can be decided by its approval workflow.");
        }
    }

    private void Apply(SchemeChangeDetails details, IReadOnlyList<SchemeChangeDecision> resolvedDecisions)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(resolvedDecisions);
        if (details.ToAssignmentType is null || details.EffectiveDate is null || details.TrimmedReason is null)
        {
            throw new ArgumentException("Validate the details first.", nameof(details));
        }

        ToAssignmentType = details.ToAssignmentType.Value;
        ToLeaveSchemeId = ToAssignmentType == AssignmentType.Scheme ? details.ToLeaveSchemeId : null;
        EffectiveDate = details.EffectiveDate.Value;
        Reason = details.TrimmedReason;
        decisions = [.. resolvedDecisions];
    }

    private SchemeChange Copy(int userId, DateTime now) => new()
    {
        Id = Id,
        EmployeeId = EmployeeId,
        FromAssignmentId = FromAssignmentId,
        ToAssignmentType = ToAssignmentType,
        ToLeaveSchemeId = ToLeaveSchemeId,
        EffectiveDate = EffectiveDate,
        Reason = Reason,
        Status = Status,
        NewAssignmentId = NewAssignmentId,
        SubmittedBy = SubmittedBy,
        SubmittedDate = SubmittedDate,
        DecisionBy = DecisionBy,
        DecisionDate = DecisionDate,
        DecisionReason = DecisionReason,
        CancelledBy = CancelledBy,
        CancelledDate = CancelledDate,
        CancellationReason = CancellationReason,
        CreatedBy = CreatedBy,
        CreatedDate = CreatedDate,
        ModifiedBy = userId,
        ModifiedDate = AuditStamp.Next(now, ModifiedDate ?? CreatedDate),
        decisions = [.. decisions],
    };
}

/// <summary>
/// One row of dbo.Leave_SchemeChangeType: the decision for an ending type (its action and, for a transfer, the target)
/// or a new type (an optional cycle start date). Continuing types have no row.
/// </summary>
public sealed record SchemeChangeDecision(
    int LeaveTypeId,
    SchemeChangeTypeGroup TypeGroup,
    SchemeChangeAction? Action,
    int? TargetLeaveTypeId,
    DateOnly? CycleStartDate)
{
    public static SchemeChangeDecision Ending(int leaveTypeId, SchemeChangeAction action, int? targetLeaveTypeId)
    {
        if ((action == SchemeChangeAction.Transfer) != (targetLeaveTypeId is not null))
        {
            throw new ArgumentException("A transfer has a target Leave Type; Forfeit and Encash have none.", nameof(targetLeaveTypeId));
        }

        return new(leaveTypeId, SchemeChangeTypeGroup.Ending, action, targetLeaveTypeId, null);
    }

    public static SchemeChangeDecision New(int leaveTypeId, DateOnly? cycleStartDate) =>
        new(leaveTypeId, SchemeChangeTypeGroup.New, null, null, cycleStartDate);
}

/// <summary>A snapshot of a scheme change after each change (dbo.Leave_SchemeChangeHistory).</summary>
public sealed class SchemeChangeHistory
{
    public const int DecisionsMaxLength = 2000;

    private SchemeChangeHistory()
    {
    }

    public long Id { get; private set; }

    public int SchemeChangeId { get; private set; }

    public SchemeChangeChangeType ChangeType { get; private set; }

    public AssignmentType ToAssignmentType { get; private set; }

    public int? ToLeaveSchemeId { get; private set; }

    public DateOnly EffectiveDate { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public LeaveRequestStatus Status { get; private set; }

    /// <summary>A readable summary of the decisions, e.g. "Study Leave: Forfeit; Annual Leave: Transfer to Annual Leave (Senior)".</summary>
    public string? Decisions { get; private set; }

    /// <summary>Why it was declined or cancelled, or the approval comment.</summary>
    public string? ChangeReason { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static SchemeChangeHistory Capture(
        SchemeChange change,
        SchemeChangeChangeType changeType,
        string? decisionSummary,
        string? changeReason,
        int userId,
        DateTime now)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Id <= 0)
        {
            throw new InvalidOperationException("Save the scheme change before recording its history.");
        }

        return new SchemeChangeHistory
        {
            SchemeChangeId = change.Id,
            ChangeType = changeType,
            ToAssignmentType = change.ToAssignmentType,
            ToLeaveSchemeId = change.ToLeaveSchemeId,
            EffectiveDate = change.EffectiveDate,
            Reason = change.Reason,
            Status = change.Status,
            Decisions = Truncate(decisionSummary, DecisionsMaxLength),
            ChangeReason = Truncate(changeReason, SchemeChangeDetails.ReasonMaxLength),
            ChangedBy = userId,
            ChangedDate = now,
        };
    }

    /// <summary>"Study Leave: Forfeit; Annual Leave: Transfer to Annual Leave (Senior); Sick Leave: new, cycles from 01/07/2027".</summary>
    public static string? Summarise(IEnumerable<SchemeChangeDecision> decisions, IReadOnlyDictionary<int, string> leaveTypeNames)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        ArgumentNullException.ThrowIfNull(leaveTypeNames);
        string Name(int id) => leaveTypeNames.GetValueOrDefault(id) ?? $"Leave Type {id.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        var parts = decisions
            .OrderBy(d => d.TypeGroup)
            .ThenBy(d => Name(d.LeaveTypeId), StringComparer.OrdinalIgnoreCase)
            .Select(d => d.TypeGroup == SchemeChangeTypeGroup.Ending
                ? $"{Name(d.LeaveTypeId)}: {(d.Action == SchemeChangeAction.Transfer ? $"Transfer to {Name(d.TargetLeaveTypeId!.Value)}" : d.Action.ToString())}"
                : $"{Name(d.LeaveTypeId)}: new{(d.CycleStartDate is DateOnly start ? $", cycles from {AssignmentRules.Date(start)}" : string.Empty)}")
            .ToList();
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length <= max ? value : value[..(max - 1)] + "…";
}

/// <summary>A Leave Type the change affects, as grouped by <see cref="SchemeChangeGroups"/>.</summary>
public sealed record SchemeChangeTypeImpact(LeaveType LeaveType, SchemeChangeTypeGroup Group);

/// <summary>
/// Groups the employee's Leave Types at the effective date (employment-change design §4.2): Continuing in both the old
/// and the new entitlement, Ending in the old only, New in the new only. Entitlement means the scheme's links (and the
/// additional Leave Types) covering the day before the effective date (old) or the effective date (new), for the
/// employee's gender.
/// </summary>
public static class SchemeChangeGroups
{
    public static IReadOnlyList<SchemeChangeTypeImpact> Group(IEnumerable<LeaveType> oldTypes, IEnumerable<LeaveType> newTypes)
    {
        ArgumentNullException.ThrowIfNull(oldTypes);
        ArgumentNullException.ThrowIfNull(newTypes);
        var before = oldTypes.DistinctBy(t => t.Id).ToDictionary(t => t.Id);
        var after = newTypes.DistinctBy(t => t.Id).ToDictionary(t => t.Id);
        return [.. before.Values.Concat(after.Values.Where(t => !before.ContainsKey(t.Id)))
            .Select(t => new SchemeChangeTypeImpact(t, (before.ContainsKey(t.Id), after.ContainsKey(t.Id)) switch
            {
                (true, true) => SchemeChangeTypeGroup.Continuing,
                (true, false) => SchemeChangeTypeGroup.Ending,
                _ => SchemeChangeTypeGroup.New,
            }))
            .OrderBy(i => i.Group)
            .ThenBy(i => i.LeaveType.Description, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// The decisions to store: one per ending type (HR's choice when it is valid, otherwise the E3 default) and one per
    /// new type (with HR's cycle start date, if any). Returns why a choice is not valid, per Leave Type.
    /// </summary>
    public static (IReadOnlyList<SchemeChangeDecision> Decisions, IReadOnlyList<FieldError> Errors) Resolve(
        IReadOnlyList<SchemeChangeTypeImpact> groups,
        IReadOnlyList<SchemeChangeDecisionInput> inputs,
        DateOnly effectiveDate)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(inputs);
        var chosen = inputs.ToDictionary(i => i.LeaveTypeId);
        var newEntitlement = groups.Where(g => g.Group != SchemeChangeTypeGroup.Ending).Select(g => g.LeaveType).ToList();
        var decisions = new List<SchemeChangeDecision>();
        var errors = new List<FieldError>();
        foreach (var impact in groups)
        {
            var type = impact.LeaveType;
            var input = chosen.GetValueOrDefault(type.Id);
            switch (impact.Group)
            {
                case SchemeChangeTypeGroup.Ending:
                    var (defaultAction, defaultTarget) = SchemeChangeCalculator.DefaultAction(type, newEntitlement);
                    var action = input?.Action ?? defaultAction;
                    if (action != SchemeChangeAction.Transfer)
                    {
                        decisions.Add(SchemeChangeDecision.Ending(type.Id, action, null));
                        break;
                    }

                    var targetId = input?.Action is null ? defaultTarget?.Id : input.TargetLeaveTypeId;
                    var target = newEntitlement.FirstOrDefault(t => t.Id == targetId);
                    if (target is null)
                    {
                        errors.Add(new($"Decisions[{type.Id}]", $"{type.Description}: choose a Leave Type of the new entitlement to transfer the balance to."));
                    }
                    else if (!SchemeChangeCalculator.CanTransfer(type, target))
                    {
                        errors.Add(new($"Decisions[{type.Id}]", target.BalanceUnit != type.BalanceUnit
                            ? $"{type.Description} is kept in {Unit(type.BalanceUnit)} and {target.Description} in {Unit(target.BalanceUnit)}; a balance can only be transferred to a Leave Type with the same unit."
                            : $"{target.Description} has no Leave Type Rules, so it cannot receive a transfer."));
                    }
                    else
                    {
                        decisions.Add(SchemeChangeDecision.Ending(type.Id, SchemeChangeAction.Transfer, target.Id));
                    }

                    break;

                case SchemeChangeTypeGroup.New:
                    if (input?.CycleStartDate is DateOnly start && start < effectiveDate)
                    {
                        errors.Add(new($"Decisions[{type.Id}]", $"{type.Description}: the cycle start date cannot be before the effective date ({AssignmentRules.Date(effectiveDate)})."));
                    }

                    decisions.Add(SchemeChangeDecision.New(type.Id, input?.CycleStartDate == effectiveDate ? null : input?.CycleStartDate));
                    break;
            }
        }

        return (decisions, errors);
    }

    private static string Unit(BalanceUnit unit) => unit == BalanceUnit.Hours ? "hours" : "days";
}
