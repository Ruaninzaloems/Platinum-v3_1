using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.SchemeChanges;

namespace Platinum.Leave.Application.SchemeChanges;

/// <summary>
/// Final approval of a scheme change (employment-change design §4.3, revised), in the approval's database transaction,
/// which already holds the employee's balance lock; the entitlement lock is taken next (nothing takes them in the other
/// order). Every check is run again; then:
/// <list type="number">
/// <item>the replaced assignment ends the day before the effective date, and the new assignment (or Not Entitled) starts
/// on it, both with history rows carrying the change's Id;</item>
/// <item>additional Leave Types are reconciled with the new coverage (an extra the new scheme provides is superseded,
/// one it no longer provides becomes Active again);</item>
/// <item>new Leave Types with the Employee Start Date cycle basis get their cycle start date (Source 2);</item>
/// <item>the change becomes Approved with its new assignment, and history;</item>
/// <item>when the effective date has come, the ending types' balances are closed at once (otherwise the daily pass does
/// it from the effective date).</item>
/// </list>
/// A refusal rolls the whole approval back; the approver can decline instead.
/// </summary>
public sealed class SchemeChangePostingHandler(
    ISchemeChangeRepository changes,
    SchemeChangeChecks checks,
    SchemeChangeClosingService closing,
    IEmployeeAssignmentRepository assignments,
    IEmployeeExtraRepository extras,
    IEmployeeCycleStartRepository cycleStarts,
    IEntitlementLock entitlementLock,
    IApprovalRepository approvals,
    ILeaveTypeRepository leaveTypes,
    TimeProvider timeProvider) : IApprovalPostingHandler
{
    public bool PostsFor(ApprovalTransactionType type) => type == ApprovalTransactionType.SchemeChange;

    public async Task<string?> PostAsync(ApprovalSubjectRef subject, int userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var change = await changes.GetAsync(subject.Id, cancellationToken);
        if (change is null || change.Status != LeaveRequestStatus.Submitted)
        {
            return "This scheme change is no longer awaiting approval. Refresh it.";
        }

        await entitlementLock.AcquireAsync(cancellationToken);
        var evaluation = await checks.EvaluateAsync(change.EmployeeId, change.Details, change.Id, includeBlocking: true, cancellationToken);
        if (!evaluation.IsValid)
        {
            return $"{change.DocumentNumber} can no longer be approved: {string.Join(" ", evaluation.Errors.Select(e => e.Message).Distinct())} Decline it, and capture a new scheme change.";
        }

        if (evaluation.From is not { } from || from.Id != change.FromAssignmentId)
        {
            return $"The employee's assignments changed after {change.DocumentNumber} was captured. Decline it, and capture a new scheme change.";
        }

        var now = UtcNowToTheSecond();
        var today = DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);
        var note = $"Scheme change {change.DocumentNumber}: {change.Reason}";
        if (note.Length > AssignmentDetails.ReasonMaxLength)
        {
            note = note[..(AssignmentDetails.ReasonMaxLength - 1)] + "…";
        }

        // 1. End the replaced assignment and add the new one.
        var ended = from.WithChanges(
            new AssignmentDetails(from.AssignmentType, from.LeaveSchemeId, from.StartDate, change.LastDayOfOldAssignment, from.Reason), userId, now);
        if (!await assignments.TryUpdateAsync(ended, from, cancellationToken))
        {
            return $"The employee's assignment was changed by someone else meanwhile. Refresh {change.DocumentNumber} and try again.";
        }

        await assignments.AddHistoryAsync(
            EmployeeLeaveAssignmentHistory.Capture(ended, AssignmentChangeType.Ended, today, note, userId, now, change.Id), cancellationToken);

        var added = EmployeeLeaveAssignment.Create(
            change.EmployeeId,
            new AssignmentDetails(change.ToAssignmentType, change.ToLeaveSchemeId, change.EffectiveDate,
                from.EndDate == AssignmentDetails.OpenEnd ? null : from.EndDate, change.Reason),
            userId,
            now);
        await assignments.InsertAsync(added, cancellationToken);
        await assignments.AddHistoryAsync(
            EmployeeLeaveAssignmentHistory.Capture(added, AssignmentChangeType.Created, today, note, userId, now, change.Id), cancellationToken);

        // 2. Additional Leave Types follow the new coverage.
        var after = await assignments.GetAssignmentsAsync(change.EmployeeId, cancellationToken);
        var schemes = evaluation.Data.Schemes.ToDictionary(s => s.Id);
        var plans = ExtraReconciliation.Plan(after, await extras.GetExtrasAsync(change.EmployeeId, cancellationToken), schemes, resolutions: null);
        if (plans.Any(p => p.HasUnresolvedLoss))
        {
            return "This change would leave additional Leave Types without a scheme. End or cancel them on Employee Leave Schemes, then approve again.";
        }

        foreach (var plan in plans)
        {
            await ExtraReconciliation.ApplyAsync(extras, change.EmployeeId, plan, null, note, userId, now, today, cancellationToken);
        }

        // 3. Cycle start dates of new Leave Types (only the Employee Start Date basis uses them).
        var existing = evaluation.Data.CycleStarts ?? [];
        foreach (var decision in evaluation.Decisions.Where(d => d.TypeGroup == SchemeChangeTypeGroup.New))
        {
            var start = decision.CycleStartDate ?? change.EffectiveDate;
            if (await leaveTypes.GetAsync(decision.LeaveTypeId, cancellationToken) is not { CycleStartBasis: CycleStartBasis.EmployeeStartDate }
                || existing.Any(c => c.EmployeeId == change.EmployeeId && c.LeaveTypeId == decision.LeaveTypeId && c.StartDate == start && c.Status == AssignmentStatus.Active))
            {
                continue;
            }

            var row = EmployeeCycleStart.Create(change.EmployeeId, decision.LeaveTypeId, start, $"Scheme change {change.DocumentNumber}",
                CycleStartSource.SchemeChange, change.Id, userId, now);
            await cycleStarts.InsertAsync(row, cancellationToken);
            await cycleStarts.AddHistoryAsync(EmployeeCycleStartHistory.Capture(row, CycleStartChangeType.Created, null, userId, now), cancellationToken);
        }

        // 4. Approved, with the decisions as they stand now.
        var decisionBy = (await approvals.GetCurrentAsync(subject, cancellationToken))?.CompletedBy;
        var approved = change.WithDecisions(evaluation.Decisions, userId, now).ApprovedByWorkflow(added.Id, decisionBy, userId, now);
        if (!await changes.TryUpdateAsync(approved, change, cancellationToken))
        {
            return $"{change.DocumentNumber} was changed by someone else meanwhile. Refresh it and try again.";
        }

        var names = evaluation.Groups.ToDictionary(g => g.LeaveType.Id, g => g.LeaveType.Description);
        await changes.AddHistoryAsync(
            SchemeChangeHistory.Capture(approved, SchemeChangeChangeType.Approved, SchemeChangeHistory.Summarise(approved.Decisions, names), null, userId, now),
            cancellationToken);

        // 5. Close the ending types now when the change has already taken effect.
        if (approved.EffectiveDate <= today)
        {
            await closing.CloseAsync(approved, userId, cancellationToken);
        }

        return null;
    }

    public Task ReverseAsync(ApprovalSubjectRef subject, int userId, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("An approved scheme change is never cancelled: a new scheme change undoes it.");

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
