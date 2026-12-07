using System.Globalization;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Domain.Configuration.LeaveSchemes;

/// <summary>
/// Editable scheme header values; a null <see cref="EndDate"/> means open-ended. <see cref="ConditionOfServiceId"/> is a
/// Payroll_ConditionOfService.ConditionOfService_ID (its existence is checked by the service).
/// </summary>
public sealed record LeaveSchemeDetails(string? Description, int? ConditionOfServiceId, DateOnly? StartDate, DateOnly? EndDate)
{
    public const int DescriptionMaxLength = 200;

    public IReadOnlyList<FieldError> Validate()
    {
        var errors = new List<FieldError>();
        var description = Description?.Trim();
        if (string.IsNullOrEmpty(description))
        {
            errors.Add(new(nameof(Description), "Description is required."));
        }
        else if (description.Length > DescriptionMaxLength)
        {
            errors.Add(new(nameof(Description), $"Description cannot be longer than {DescriptionMaxLength} characters."));
        }

        if (ConditionOfServiceId is null)
        {
            errors.Add(new(nameof(ConditionOfServiceId), "Condition of Service is required."));
        }

        if (StartDate is null)
        {
            errors.Add(new(nameof(StartDate), "Start Date is required."));
        }
        else if (EndDate is DateOnly end && end < StartDate)
        {
            errors.Add(new(nameof(EndDate), "End Date cannot be before the scheme Start Date."));
        }

        return errors;
    }
}

/// <summary>
/// A requested link: <see cref="Id"/> null adds a Leave Type; an existing Id with <see cref="Remove"/> removes it,
/// otherwise its dates are set. A null <see cref="EndDate"/> means open-ended.
/// </summary>
public sealed record SchemeLinkInput(int? Id, int? LeaveTypeId, DateOnly? StartDate, DateOnly? EndDate, bool Remove);

public enum SchemeLinkAction
{
    Add,
    Update,

    /// <summary>A link that has taken effect is removed by end-dating it.</summary>
    EndDate,

    /// <summary>A link that never took effect is physically deleted.</summary>
    Delete,
}

/// <summary>One planned link change; <see cref="Link"/> is null for an addition.</summary>
public sealed record PlannedLinkChange(SchemeLinkAction Action, LeaveSchemeLeaveType? Link, int LeaveTypeId, DateOnly StartDate, DateOnly EndDate);

/// <summary>A validated (or rejected) set of changes to apply with <see cref="LeaveScheme.Apply"/>.</summary>
public sealed record SchemeEditPlan(
    IReadOnlyList<FieldError> Errors,
    LeaveSchemeDetails Header,
    bool HeaderChanged,
    IReadOnlyList<PlannedLinkChange> LinkChanges)
{
    public bool IsValid => Errors.Count == 0;

    public bool HasChanges => HeaderChanged || LinkChanges.Count > 0;
}

/// <summary>What <see cref="LeaveScheme.Apply"/> changed, for the history records.</summary>
public sealed record SchemeChanges(
    bool HeaderChanged,
    IReadOnlyList<LeaveSchemeLeaveType> Added,
    IReadOnlyList<LeaveSchemeLeaveType> Updated,
    IReadOnlyList<LeaveSchemeLeaveType> EndDated,
    IReadOnlyList<LeaveSchemeLeaveType> Deleted);

/// <summary>
/// A Leave Scheme (dbo.Leave_Scheme): a description, validity dates and the Leave Types it contains. It has no
/// employee classification fields; HR assigns schemes to employees explicitly. Saved schemes are ended, never deleted.
/// </summary>
public sealed class LeaveScheme
{
    private readonly List<LeaveSchemeLeaveType> links = [];

    private LeaveScheme()
    {
    }

    public int Id { get; private set; }

    public string Description { get; private set; } = string.Empty;

    /// <summary>Payroll_ConditionOfService.ConditionOfService_ID.</summary>
    public int ConditionOfServiceId { get; private set; }

    public DateOnly StartDate { get; private set; }

    /// <summary><see cref="ValueRules.OpenEndDate"/> when open-ended.</summary>
    public DateOnly EndDate { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    public IReadOnlyCollection<LeaveSchemeLeaveType> Links => links;

    /// <summary>
    /// Optimistic-concurrency version. Every change to the scheme or its links moves it on, so concurrent saves of the
    /// same scheme (including overlapping link changes) cannot both succeed.
    /// </summary>
    public long Version => AuditStamp.Version(CreatedDate, ModifiedDate);

    public bool IsOpenEnded => EndDate == ValueRules.OpenEndDate;

    public LeaveSchemeDetails Details => new(Description, ConditionOfServiceId, StartDate, IsOpenEnded ? null : EndDate);

    public static LeaveScheme Create(LeaveSchemeDetails details, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(details);
        return new LeaveScheme
        {
            Description = details.Description!.Trim(),
            ConditionOfServiceId = details.ConditionOfServiceId!.Value,
            StartDate = details.StartDate!.Value,
            EndDate = details.EndDate ?? ValueRules.OpenEndDate,
            CreatedBy = userId,
            CreatedDate = now,
        };
    }

    /// <summary>
    /// Plans a header and link edit and validates the resulting scheme as a whole: date ranges, every link inside both
    /// the scheme and its Leave Type validity, and no overlapping links for the same Leave Type. Nothing is changed.
    /// </summary>
    public SchemeEditPlan Plan(
        LeaveSchemeDetails details,
        IReadOnlyList<SchemeLinkInput> inputs,
        IReadOnlyDictionary<int, LeaveTypePeriod> leaveTypes,
        DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(leaveTypes);

        var errors = details.Validate().ToList();
        var header = details with { Description = details.Description?.Trim() };
        var changes = new List<PlannedLinkChange>();

        // Final state: one entry per link that will exist, with the input index it came from (null when not sent).
        var final = new List<(int? Index, int LeaveTypeId, DateOnly Start, DateOnly End)>();
        var handled = new HashSet<int>();

        for (var index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index];
            var field = $"Links[{index}]";

            if (input.Id is not int linkId)
            {
                if (input.Remove)
                {
                    continue; // added and removed again before saving
                }

                if (input.LeaveTypeId is not int typeId || !leaveTypes.ContainsKey(typeId))
                {
                    errors.Add(new($"{field}.LeaveTypeId", "Select a valid Leave Type."));
                    continue;
                }

                if (!ValidRange(errors, field, input.StartDate, input.EndDate))
                {
                    continue;
                }

                var end = input.EndDate ?? ValueRules.OpenEndDate;
                changes.Add(new(SchemeLinkAction.Add, null, typeId, input.StartDate!.Value, end));
                final.Add((index, typeId, input.StartDate.Value, end));
                continue;
            }

            var link = links.FirstOrDefault(existing => existing.Id == linkId);
            if (link is null || !handled.Add(linkId))
            {
                errors.Add(new(field, "This Leave Type link no longer belongs to the scheme. Reload the scheme and try again."));
                continue;
            }

            if (input.Remove)
            {
                if (!link.HasTakenEffect(today))
                {
                    changes.Add(new(SchemeLinkAction.Delete, link, link.LeaveTypeId, link.StartDate, link.EndDate));
                    continue;
                }

                var removalEnd = RemovalEndDate(link, today);
                if (link.EndDate <= removalEnd)
                {
                    errors.Add(new(field, $"This Leave Type already ended on {Format(link.EndDate)}."));
                    final.Add((index, link.LeaveTypeId, link.StartDate, link.EndDate));
                    continue;
                }

                changes.Add(new(SchemeLinkAction.EndDate, link, link.LeaveTypeId, link.StartDate, removalEnd));
                final.Add((index, link.LeaveTypeId, link.StartDate, removalEnd));
                continue;
            }

            if (!ValidRange(errors, field, input.StartDate, input.EndDate))
            {
                final.Add((index, link.LeaveTypeId, link.StartDate, link.EndDate));
                continue;
            }

            var newEnd = input.EndDate ?? ValueRules.OpenEndDate;
            if (input.StartDate != link.StartDate || newEnd != link.EndDate)
            {
                changes.Add(new(SchemeLinkAction.Update, link, link.LeaveTypeId, input.StartDate!.Value, newEnd));
            }

            final.Add((index, link.LeaveTypeId, input.StartDate!.Value, newEnd));
        }

        foreach (var link in links.Where(link => !handled.Contains(link.Id)))
        {
            final.Add((null, link.LeaveTypeId, link.StartDate, link.EndDate));
        }

        if (header.StartDate is DateOnly schemeStart && !errors.Any(error => error.Field is nameof(LeaveSchemeDetails.EndDate)))
        {
            ValidateFinalLinks(errors, final, schemeStart, header.EndDate ?? ValueRules.OpenEndDate, leaveTypes);
        }

        var headerChanged = Id == 0 || header != Details;
        return new SchemeEditPlan(errors, header, headerChanged, changes);
    }

    /// <summary>Plans ending the scheme on <paramref name="endDate"/>: later links are shortened and future ones deleted.</summary>
    public SchemeEditPlan PlanEnd(DateOnly endDate, DateOnly today)
    {
        var errors = new List<FieldError>();
        var earliest = StartDate > today ? StartDate : today;
        if (endDate < earliest)
        {
            errors.Add(new(nameof(EndDate), $"End Date must be on or after {Format(earliest)}."));
        }
        else if (endDate >= EndDate)
        {
            errors.Add(new(nameof(EndDate), IsOpenEnded
                ? "End Date is required."
                : $"The scheme already ends on {Format(EndDate)}; choose an earlier date."));
        }

        var changes = new List<PlannedLinkChange>();
        if (errors.Count == 0)
        {
            foreach (var link in links)
            {
                if (link.StartDate > endDate)
                {
                    // Starts after the new end (so after today): it never takes effect.
                    changes.Add(new(SchemeLinkAction.Delete, link, link.LeaveTypeId, link.StartDate, link.EndDate));
                }
                else if (link.EndDate > endDate)
                {
                    changes.Add(new(SchemeLinkAction.EndDate, link, link.LeaveTypeId, link.StartDate, endDate));
                }
            }
        }

        return new SchemeEditPlan(errors, Details with { EndDate = endDate }, HeaderChanged: true, changes);
    }

    /// <summary>Applies a valid plan. Every applied change moves the scheme version on, including link-only changes.</summary>
    public SchemeChanges Apply(SchemeEditPlan plan, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!plan.IsValid)
        {
            throw new InvalidOperationException("Only a valid plan can be applied.");
        }

        var added = new List<LeaveSchemeLeaveType>();
        var updated = new List<LeaveSchemeLeaveType>();
        var endDated = new List<LeaveSchemeLeaveType>();
        var deleted = new List<LeaveSchemeLeaveType>();

        if (plan.HeaderChanged)
        {
            Description = plan.Header.Description!;
            ConditionOfServiceId = plan.Header.ConditionOfServiceId!.Value;
            StartDate = plan.Header.StartDate!.Value;
            EndDate = plan.Header.EndDate ?? ValueRules.OpenEndDate;
        }

        foreach (var change in plan.LinkChanges)
        {
            switch (change.Action)
            {
                case SchemeLinkAction.Add:
                    var link = LeaveSchemeLeaveType.Create(Id, change.LeaveTypeId, change.StartDate, change.EndDate, userId, now);
                    links.Add(link);
                    added.Add(link);
                    break;
                case SchemeLinkAction.Update:
                    change.Link!.SetDates(change.StartDate, change.EndDate, userId, now);
                    updated.Add(change.Link);
                    break;
                case SchemeLinkAction.EndDate:
                    change.Link!.SetDates(change.StartDate, change.EndDate, userId, now);
                    endDated.Add(change.Link);
                    break;
                case SchemeLinkAction.Delete:
                    links.Remove(change.Link!);
                    deleted.Add(change.Link!);
                    break;
                default:
                    throw new InvalidOperationException($"Unknown link action {change.Action}.");
            }
        }

        if (Id != 0 && plan.HasChanges)
        {
            ModifiedBy = userId;
            ModifiedDate = AuditStamp.Next(now, ModifiedDate ?? CreatedDate);
        }

        return new SchemeChanges(plan.HeaderChanged, added, updated, endDated, deleted);
    }

    /// <summary>
    /// End date given to a link removed today: yesterday, so it no longer applies from today; a link that only started
    /// today keeps today as its single day.
    /// </summary>
    public static DateOnly RemovalEndDate(LeaveSchemeLeaveType link, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(link);
        var yesterday = today.AddDays(-1);
        return link.StartDate > yesterday ? link.StartDate : yesterday;
    }

    /// <summary>Default start of a newly added link: the latest of today, the scheme start and the Leave Type start.</summary>
    public static DateOnly DefaultLinkStart(DateOnly today, DateOnly schemeStart, DateOnly leaveTypeStart)
    {
        var latest = today > schemeStart ? today : schemeStart;
        return leaveTypeStart > latest ? leaveTypeStart : latest;
    }

    private static bool ValidRange(List<FieldError> errors, string field, DateOnly? start, DateOnly? end)
    {
        if (start is null)
        {
            errors.Add(new($"{field}.StartDate", "Start Date is required."));
            return false;
        }

        if (end is DateOnly endDate && endDate < start)
        {
            errors.Add(new($"{field}.EndDate", "End Date cannot be before Start Date."));
            return false;
        }

        return true;
    }

    private static void ValidateFinalLinks(
        List<FieldError> errors,
        List<(int? Index, int LeaveTypeId, DateOnly Start, DateOnly End)> final,
        DateOnly schemeStart,
        DateOnly schemeEnd,
        IReadOnlyDictionary<int, LeaveTypePeriod> leaveTypes)
    {
        var outsideScheme = 0;
        foreach (var link in final)
        {
            var name = leaveTypes.TryGetValue(link.LeaveTypeId, out var type) ? type.Description : $"Leave Type {link.LeaveTypeId}";
            var field = link.Index is int index ? $"Links[{index}].StartDate" : "Links";

            if (link.Start < schemeStart || link.End > schemeEnd)
            {
                outsideScheme++;
                errors.Add(new(field, $"{name} ({Range(link.Start, link.End)}) must fall within the scheme dates ({Range(schemeStart, schemeEnd)})."));
            }

            if (type is not null && (link.Start < type.StartDate || link.End > type.EndDate))
            {
                errors.Add(new(field, $"{name} is only valid {Range(type.StartDate, type.EndDate)}; the link dates must fall within that period."));
            }
        }

        foreach (var group in final.GroupBy(link => link.LeaveTypeId))
        {
            var ordered = group.OrderBy(link => link.Start).ToList();
            for (var i = 1; i < ordered.Count; i++)
            {
                if (ordered[i].Start <= ordered[i - 1].End)
                {
                    var name = leaveTypes.TryGetValue(group.Key, out var type) ? type.Description : $"Leave Type {group.Key}";
                    var field = ordered[i].Index is int index ? $"Links[{index}].StartDate" : "Links";
                    errors.Add(new(field, $"{name} is already linked {Range(ordered[i - 1].Start, ordered[i - 1].End)}; links for the same Leave Type cannot overlap."));
                }
            }
        }

        if (outsideScheme > 0)
        {
            errors.Add(new(nameof(LeaveSchemeDetails.EndDate),
                outsideScheme == 1
                    ? "One linked Leave Type falls outside these scheme dates; adjust or remove it."
                    : $"{outsideScheme} linked Leave Types fall outside these scheme dates; adjust or remove them."));
        }
    }

    private static string Format(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string Range(DateOnly start, DateOnly end) =>
        end == ValueRules.OpenEndDate ? $"from {Format(start)} (open-ended)" : $"from {Format(start)} to {Format(end)}";
}
