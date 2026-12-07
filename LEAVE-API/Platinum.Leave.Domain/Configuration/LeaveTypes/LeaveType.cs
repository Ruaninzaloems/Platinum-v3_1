using System.Globalization;

namespace Platinum.Leave.Domain.Configuration.LeaveTypes;

/// <summary>
/// A Leave Type header (dbo.Leave_Type) and its deduction-priority rules. Schemes inherit these rules unchanged.
/// </summary>
public sealed class LeaveType
{
    private readonly List<LeaveTypeRule> rules = [];

    private LeaveType()
    {
    }

    public int Id { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public int LeaveClassificationId { get; private set; }

    public LeaveBaseType LeaveBaseType { get; private set; }

    public bool IncludePublicHolidays { get; private set; }

    public BalanceUnit BalanceUnit { get; private set; }

    /// <summary>Const_Gender.Gender_ID; null = applies to all genders.</summary>
    public int? ApplicableGenderId { get; private set; }

    public CycleStartBasis CycleStartBasis { get; private set; }

    public DateOnly? CycleStartDate { get; private set; }

    public int CycleLengthMonths { get; private set; }

    public decimal? MaxAccumulation { get; private set; }

    public bool DisplayBalanceOnPayslip { get; private set; }

    public bool DocumentRequired { get; private set; }

    public decimal? DocumentRequiredAfterDays { get; private set; }

    public int? DocumentRequiredAfterOccurrences { get; private set; }

    public int? DocumentOccurrencePeriodWeeks { get; private set; }

    public bool AllowNegativeBalance { get; private set; }

    public decimal? NegativeBalanceLimit { get; private set; }

    public bool AllowEncashment { get; private set; }

    public decimal? MinEncashment { get; private set; }

    public decimal? MaxEncashment { get; private set; }

    public bool EncashOnTermination { get; private set; }

    public DateOnly StartDate { get; private set; }

    /// <summary><see cref="ValueRules.OpenEndDate"/> when open-ended.</summary>
    public DateOnly EndDate { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    public IReadOnlyCollection<LeaveTypeRule> Rules => rules;

    public long Version => AuditStamp.Version(CreatedDate, ModifiedDate);

    /// <summary>The priority the next added rule receives: one more than the highest used, starting at 1.</summary>
    public int NextDeductionPriority => rules.Count == 0 ? 1 : rules.Max(rule => rule.DeductionPriority) + 1;

    public LeaveTypeDetails Details => new(
        Description,
        LeaveClassificationId,
        LeaveBaseType,
        IncludePublicHolidays,
        BalanceUnit,
        ApplicableGenderId,
        CycleStartBasis,
        CycleStartDate,
        CycleLengthMonths,
        MaxAccumulation,
        DisplayBalanceOnPayslip,
        DocumentRequired,
        DocumentRequiredAfterDays,
        DocumentRequiredAfterOccurrences,
        DocumentOccurrencePeriodWeeks,
        AllowNegativeBalance,
        NegativeBalanceLimit,
        AllowEncashment,
        MinEncashment,
        MaxEncashment,
        EncashOnTermination,
        StartDate,
        EndDate == ValueRules.OpenEndDate ? null : EndDate);

    /// <summary>Creates a Leave Type from values that passed <see cref="LeaveTypeDetails.Validate"/>.</summary>
    public static LeaveType Create(LeaveTypeDetails details, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(details);

        var leaveType = new LeaveType { CreatedBy = userId, CreatedDate = now };
        leaveType.Apply(details);
        return leaveType;
    }

    /// <summary>Applies validated values; returns false (and changes nothing) when they equal the stored ones.</summary>
    public bool Update(LeaveTypeDetails details, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(details);

        if (Normalize(details) == Details)
        {
            return false;
        }

        Apply(details);
        ModifiedBy = userId;
        ModifiedDate = AuditStamp.Next(now, ModifiedDate ?? CreatedDate);
        return true;
    }

    /// <summary>Header dates must keep covering every rule's validity period.</summary>
    public IReadOnlyList<FieldError> ValidateAgainstRules(LeaveTypeDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);

        var errors = new List<FieldError>();
        if (details.StartDate is not DateOnly start)
        {
            return errors;
        }

        var end = details.EndDate ?? ValueRules.OpenEndDate;
        foreach (var rule in rules.OrderBy(rule => rule.DeductionPriority))
        {
            if (rule.StartDate < start)
            {
                errors.Add(new(nameof(LeaveTypeDetails.StartDate),
                    $"Start Date cannot be after the start of Deduction Priority {rule.DeductionPriority} ({Format(rule.StartDate)})."));
            }

            if (rule.EndDate > end)
            {
                errors.Add(new(nameof(LeaveTypeDetails.EndDate),
                    $"End Date cannot be before the end of Deduction Priority {rule.DeductionPriority} ({FormatEnd(rule.EndDate)})."));
            }
        }

        return errors;
    }

    /// <summary>
    /// Checks a new (<paramref name="existing"/> null) or edited rule against this Leave Type: validity inside the
    /// type's dates, no overlapping validity for the same priority, and a unique description among open-ended rules.
    /// </summary>
    public IReadOnlyList<FieldError> ValidateRule(LeaveTypeRuleDetails details, LeaveTypeRule? existing)
    {
        ArgumentNullException.ThrowIfNull(details);

        var errors = new List<FieldError>();
        var priority = existing?.DeductionPriority ?? NextDeductionPriority;
        if (existing is null && priority > ValueRules.MaxDeductionPriority)
        {
            errors.Add(new("DeductionPriority", $"A Leave Type can have at most {ValueRules.MaxDeductionPriority} deduction priorities."));
        }

        if (details.StartDate is not DateOnly start)
        {
            return errors;
        }

        var end = details.EndDate ?? ValueRules.OpenEndDate;
        if (start < StartDate)
        {
            errors.Add(new(nameof(LeaveTypeRuleDetails.StartDate),
                $"Start Date cannot be before the Leave Type Start Date ({Format(StartDate)})."));
        }

        if (end > EndDate)
        {
            errors.Add(new(nameof(LeaveTypeRuleDetails.EndDate), details.EndDate is null
                ? $"End Date is required because the Leave Type ends on {Format(EndDate)}."
                : $"End Date cannot be after the Leave Type End Date ({Format(EndDate)})."));
        }

        var others = rules.Where(rule => !ReferenceEquals(rule, existing)).ToList();

        var overlapping = others.FirstOrDefault(rule => rule.DeductionPriority == priority && rule.Overlaps(start, end));
        if (overlapping is not null)
        {
            errors.Add(new(nameof(LeaveTypeRuleDetails.StartDate),
                $"Deduction Priority {priority} already has a rule valid from {Format(overlapping.StartDate)} to {FormatEnd(overlapping.EndDate)}; validity dates for the same priority cannot overlap."));
        }

        var description = details.Description?.Trim();
        if (end == ValueRules.OpenEndDate && !string.IsNullOrEmpty(description)
            && others.Any(rule => rule.IsOpenEnded && string.Equals(rule.Description, description, StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add(new(nameof(LeaveTypeRuleDetails.Description),
                "Another open-ended deduction priority of this Leave Type already has this description."));
        }

        return errors;
    }

    /// <summary>Adds a rule (validated with <see cref="ValidateRule"/>) with the next deduction priority.</summary>
    public LeaveTypeRule AddRule(LeaveTypeRuleDetails details, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(details);

        var rule = LeaveTypeRule.Create(Id, NextDeductionPriority, details, userId, now);
        rules.Add(rule);
        return rule;
    }

    /// <summary>Applies validated values to one of this type's rules; false when nothing changed.</summary>
    public bool UpdateRule(LeaveTypeRule rule, LeaveTypeRuleDetails details, int userId, DateTime now)
    {
        EnsureOwned(rule);
        return rule.Update(details, userId, now);
    }

    public void RemoveRule(LeaveTypeRule rule)
    {
        EnsureOwned(rule);
        rules.Remove(rule);
    }

    public LeaveTypeRule? FindRule(int ruleId) => rules.FirstOrDefault(rule => rule.Id == ruleId);

    private static LeaveTypeDetails Normalize(LeaveTypeDetails details) => details with
    {
        Description = details.Description?.Trim(),
        EndDate = details.EndDate == ValueRules.OpenEndDate ? null : details.EndDate,

        // A Max Accumulation of 0 means no limit, the same as blank (accrual design B5): store it as blank.
        MaxAccumulation = details.MaxAccumulation == 0m ? null : details.MaxAccumulation,
    };

    private static string Format(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string FormatEnd(DateOnly date) => date == ValueRules.OpenEndDate ? "open-ended" : Format(date);

    private void EnsureOwned(LeaveTypeRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (!rules.Contains(rule))
        {
            throw new InvalidOperationException($"Rule {rule.Id} does not belong to Leave Type {Id}.");
        }
    }

    private void Apply(LeaveTypeDetails details)
    {
        details = Normalize(details);
        Description = details.Description!;
        LeaveClassificationId = details.LeaveClassificationId!.Value;
        LeaveBaseType = details.LeaveBaseType!.Value;
        IncludePublicHolidays = details.IncludePublicHolidays;
        BalanceUnit = details.BalanceUnit!.Value;
        ApplicableGenderId = details.ApplicableGenderId;
        CycleStartBasis = details.CycleStartBasis!.Value;
        CycleStartDate = details.CycleStartDate;
        CycleLengthMonths = details.CycleLengthMonths!.Value;
        MaxAccumulation = details.MaxAccumulation;
        DisplayBalanceOnPayslip = details.DisplayBalanceOnPayslip;
        DocumentRequired = details.DocumentRequired;
        DocumentRequiredAfterDays = details.DocumentRequiredAfterDays;
        DocumentRequiredAfterOccurrences = details.DocumentRequiredAfterOccurrences;
        DocumentOccurrencePeriodWeeks = details.DocumentOccurrencePeriodWeeks;
        AllowNegativeBalance = details.AllowNegativeBalance;
        NegativeBalanceLimit = details.NegativeBalanceLimit;
        AllowEncashment = details.AllowEncashment;
        MinEncashment = details.MinEncashment;
        MaxEncashment = details.MaxEncashment;
        EncashOnTermination = details.EncashOnTermination;
        StartDate = details.StartDate!.Value;
        EndDate = details.EndDate ?? ValueRules.OpenEndDate;
    }
}
