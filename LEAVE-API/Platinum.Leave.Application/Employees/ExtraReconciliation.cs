using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Application.Employees;

/// <summary>The rows of one employee that a change would split, supersede, re-point or leave without coverage.</summary>
public sealed record EmployeeExtrasPlan(int EmployeeId, string EmployeeName, IReadOnlyList<ExtraRowPlan> Rows);

/// <summary>
/// Shared U3 reconciliation for every write that changes scheme coverage of additional Leave Types (the extras'
/// own saves, employee assignment corrections and scheme link changes). Plans are recomputed inside the locked
/// transaction; the confirmed preview is accepted only while its fingerprint still matches.
/// </summary>
public static class ExtraReconciliation
{
    public const string ConfirmMessage =
        "This change affects additional Leave Types. Review the impact and confirm it to save.";

    public const string PreviewChangedMessage =
        "The impact on additional Leave Types changed after you reviewed it (another change was saved). Review it again.";

    /// <summary>Plans every Active and Superseded row against the coverage after the change; only rows that change are returned.</summary>
    public static IReadOnlyList<ExtraRowPlan> Plan(
        IEnumerable<EmployeeLeaveAssignment> assignments,
        IEnumerable<EmployeeExtraLeaveType> extras,
        IReadOnlyDictionary<int, SchemeFacts> schemes,
        IReadOnlyDictionary<int, ExtraResolution>? resolutions)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(extras);
        var cover = assignments.ToList();
        return [.. extras
            .Where(x => x.Status is AssignmentStatus.Active or AssignmentStatus.Superseded)
            .OrderBy(x => x.LeaveTypeId).ThenBy(x => x.StartDate).ThenBy(x => x.Id)
            .Select(x => ExtraCoverage.PlanRow(
                x,
                x.LeaveTypeId,
                x.Status,
                ExtraCoverage.Segments(x.LeaveTypeId, x.StartDate, x.EndDate, cover, schemes),
                resolutions is not null && resolutions.TryGetValue(x.Id, out var resolution) ? resolution : null))
            .Where(plan => plan.Changes)];
    }

    /// <summary>
    /// Additional Leave Types (Active or Superseded) that would no longer lie wholly inside Active scheme assignments.
    /// Removing that coverage is refused: the extras must be ended or cancelled first, explicitly.
    /// </summary>
    public static IReadOnlyList<string> WithoutSchemeAssignment(
        IEnumerable<EmployeeLeaveAssignment> assignments,
        IEnumerable<EmployeeExtraLeaveType> extras,
        IReadOnlyDictionary<int, string> leaveTypeNames)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(extras);
        ArgumentNullException.ThrowIfNull(leaveTypeNames);
        var cover = assignments.ToList();
        return [.. extras
            .Where(x => x.Status is AssignmentStatus.Active or AssignmentStatus.Superseded)
            .Where(x => ExtraCoverage.FirstDateWithoutSchemeAssignment(x.StartDate, x.EndDate, cover) is not null)
            .OrderBy(x => x.StartDate)
            .Select(x => $"{Name(x.LeaveTypeId, leaveTypeNames)} {AssignmentRules.Period(x.StartDate, x.EndDate)}" +
                (x.Status == AssignmentStatus.Superseded ? " (superseded)" : string.Empty))];
    }

    /// <summary>The preview of <paramref name="plans"/>; plans must be computed WITHOUT resolutions so the token is stable.</summary>
    public static ExtrasImpact Impact(IEnumerable<EmployeeExtrasPlan> plans, IReadOnlyDictionary<int, string> leaveTypeNames)
    {
        ArgumentNullException.ThrowIfNull(plans);
        ArgumentNullException.ThrowIfNull(leaveTypeNames);

        var items = new List<ExtraImpactItem>();
        var fingerprint = new StringBuilder();
        foreach (var employee in plans.OrderBy(p => p.EmployeeId))
        {
            foreach (var row in employee.Rows)
            {
                fingerprint.Append(CultureInfo.InvariantCulture,
                    $"{employee.EmployeeId}|{row.Row?.Id ?? 0}|{row.Row?.Version ?? 0}|{row.LeaveTypeId}");
                foreach (var segment in row.Segments)
                {
                    fingerprint.Append(CultureInfo.InvariantCulture,
                        $"|{segment.StartDate:yyyyMMdd}-{segment.EndDate:yyyyMMdd}:{(int)segment.Status}:{segment.Provider?.Key}:{segment.CoverageLost}:{segment.Resolved}");
                    items.Add(new ExtraImpactItem(
                        employee.EmployeeId,
                        employee.EmployeeName,
                        row.Row?.Id,
                        row.LeaveTypeId,
                        Name(row.LeaveTypeId, leaveTypeNames),
                        segment.StartDate,
                        segment.EndDate,
                        KindOf(segment),
                        segment.Status == AssignmentStatus.Superseded ? segment.Provider?.SchemeDescription : null));
                }

                fingerprint.Append('\n');
            }
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint.ToString()));
        return new ExtrasImpact(Convert.ToHexString(hash)[..32], items);
    }

    /// <summary>
    /// Field errors for a confirmation that does not cover the plan: a stale token, a missing resolution for a row
    /// that lost coverage, or resolutions without a change reason. Null when the confirmation is complete.
    /// </summary>
    public static string? ConfirmationProblem(ExtrasImpact impact, ExtrasConfirmation confirmation)
    {
        ArgumentNullException.ThrowIfNull(impact);
        ArgumentNullException.ThrowIfNull(confirmation);
        if (!string.Equals(impact.Token, confirmation.Token, StringComparison.Ordinal))
        {
            return confirmation.Token is null ? ConfirmMessage : PreviewChangedMessage;
        }

        var lost = impact.Items.Where(i => i.Kind == ExtraImpactKind.CoverageLost && i.ExtraId is int).Select(i => i.ExtraId!.Value).Distinct().ToList();
        if (lost.Any(id => !confirmation.Resolutions.ContainsKey(id)))
        {
            return "Choose Reinstate or Cancel for every additional Leave Type the scheme no longer provides.";
        }

        return lost.Count > 0 && confirmation.TrimmedChangeReason is null
            ? "A reason is required when resolving additional Leave Types that lose scheme coverage."
            : null;
    }

    /// <summary>
    /// Writes one row plan: the first segment updates the existing row (conditionally on its version) or becomes the
    /// new row; later segments are inserted with SplitFromId. Every row change writes a history snapshot.
    /// Returns the row holding the first segment.
    /// </summary>
    public static async Task<EmployeeExtraLeaveType> ApplyAsync(
        IEmployeeExtraRepository repository,
        int employeeId,
        ExtraRowPlan plan,
        string? newReason,
        string? changeReason,
        int userId,
        DateTime now,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(plan);
        foreach (var segment in plan.Segments)
        {
            if (segment.CoverageLost)
            {
                throw new InvalidOperationException("Resolve every segment that lost scheme coverage before applying the plan.");
            }

            if (segment.Status == AssignmentStatus.Superseded && segment.SupersededByLinkId is not > 0)
            {
                throw new InvalidOperationException("Save the scheme link before superseding additional Leave Types with it.");
            }
        }

        var split = plan.Segments.Count > 1;
        EmployeeExtraLeaveType first;
        string reason;
        if (plan.Row is null)
        {
            reason = newReason ?? throw new ArgumentException("A new additional Leave Type needs a reason.", nameof(newReason));
            first = EmployeeExtraLeaveType.Create(employeeId, plan.LeaveTypeId, reason, plan.Segments[0], null, userId, now);
            await repository.InsertExtraAsync(first, cancellationToken);
            await repository.AddExtraHistoryAsync(
                EmployeeExtraLeaveTypeHistory.Capture(first, NewRowChange(plan.Segments[0]), today, ReasonFor(plan.Segments[0], changeReason), userId, now),
                cancellationToken);
        }
        else
        {
            var before = plan.Row;
            first = before.Reshaped(plan.Segments[0], newReason, userId, now);
            if (!await repository.TryUpdateExtraAsync(first, before, cancellationToken))
            {
                throw new ConcurrencyConflictException("The additional Leave Type changed after it was read.");
            }

            reason = first.Reason;
            await repository.AddExtraHistoryAsync(
                EmployeeExtraLeaveTypeHistory.Capture(first, UpdateChange(before, first, split), today, ReasonFor(plan.Segments[0], changeReason), userId, now),
                cancellationToken);
        }

        foreach (var segment in plan.Segments.Skip(1))
        {
            var row = EmployeeExtraLeaveType.Create(employeeId, plan.LeaveTypeId, reason, segment, first.Id, userId, now);
            await repository.InsertExtraAsync(row, cancellationToken);
            await repository.AddExtraHistoryAsync(
                EmployeeExtraLeaveTypeHistory.Capture(row, NewRowChange(segment), today, ReasonFor(segment, changeReason), userId, now),
                cancellationToken);
        }

        return first;
    }

    public static string Name(int leaveTypeId, IReadOnlyDictionary<int, string> leaveTypeNames)
    {
        ArgumentNullException.ThrowIfNull(leaveTypeNames);
        return leaveTypeNames.GetValueOrDefault(leaveTypeId) ?? $"Leave Type {leaveTypeId.ToString(CultureInfo.InvariantCulture)}";
    }

    private static ExtraImpactKind KindOf(PlannedSegment segment) =>
        segment.CoverageLost ? ExtraImpactKind.CoverageLost
        : segment.Resolved == ExtraResolution.Reinstate ? ExtraImpactKind.Reinstated
        : segment.Resolved == ExtraResolution.Cancel ? ExtraImpactKind.Cancelled
        : segment.Status == AssignmentStatus.Superseded ? ExtraImpactKind.Superseded
        : ExtraImpactKind.StaysActive;

    private static ExtraChangeType NewRowChange(PlannedSegment segment) => segment.Status switch
    {
        AssignmentStatus.Superseded => ExtraChangeType.Superseded,
        AssignmentStatus.Cancelled => ExtraChangeType.Cancelled,
        _ => ExtraChangeType.Created,
    };

    private static ExtraChangeType UpdateChange(EmployeeExtraLeaveType before, EmployeeExtraLeaveType after, bool split)
    {
        if (after.Status == AssignmentStatus.Cancelled)
        {
            return ExtraChangeType.Cancelled;
        }

        if (after.Status == AssignmentStatus.Superseded
            && (before.Status != AssignmentStatus.Superseded || before.SupersededBySchemeLinkId != after.SupersededBySchemeLinkId))
        {
            return ExtraChangeType.Superseded;
        }

        var onlyEnded = !split && before.Status == after.Status && before.StartDate == after.StartDate && after.EndDate < before.EndDate
            && string.Equals(before.Reason, after.Reason, StringComparison.Ordinal);
        return onlyEnded ? ExtraChangeType.Ended : ExtraChangeType.Updated;
    }

    /// <summary>The user's reason when given; otherwise, for scheme-driven segments, which scheme provides them.</summary>
    private static string? ReasonFor(PlannedSegment segment, string? changeReason) =>
        changeReason ?? (segment.Status == AssignmentStatus.Superseded && segment.Provider is { } provider
            ? $"{provider.SchemeDescription} provides this Leave Type for these dates."
            : null);
}
