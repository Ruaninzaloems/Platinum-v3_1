using static Platinum.Leave.Domain.Configuration.LeaveTypes.ValueRules;

namespace Platinum.Leave.Domain.Configuration.LeaveTypes;

/// <summary>
/// The user-editable values of a deduction-priority rule. The priority itself is assigned by the system. Amounts are
/// in the parent Leave Type's <see cref="BalanceUnit"/>; a null <see cref="EndDate"/> means open-ended.
/// <see cref="SalaryHeadIds"/> are the EMS salary heads whose final-run wage units count as worked (Days and Hours
/// Worked rules only, accrual design C2); null or empty means none. Records compare lists by reference, so compare
/// details with <see cref="SameAs"/>.
/// </summary>
public sealed record LeaveTypeRuleDetails(
    string? Description,
    int? ServiceFrom,
    int? ServiceTo,
    ServiceUnit? ServiceUnit,
    AccrualInterval? AccrualInterval,
    decimal? AccrualAmount,
    decimal? AccrualPerUnitsWorked,
    decimal? MaxAccumulation,
    bool ProRataAccrual,
    bool ProRataOnTermination,
    bool? AllowCarryForward,
    decimal? MaxCarryForward,
    int? CarryForwardExpiryDays,
    decimal? CarryForwardBalanceThreshold,
    bool? ForfeitUnusedLeave,
    PaymentType? PaymentType,
    bool Commitment,
    DateOnly? StartDate,
    DateOnly? EndDate,
    IReadOnlyList<int>? SalaryHeadIds = null)
{
    public const string CarryForwardNeedsForfeitMessage =
        "Carry forward rules apply only when unused leave is forfeited; otherwise the whole balance carries forward.";

    public const string SalaryHeadsRequiredMessage = "Select at least one salary head counted as worked.";

    public const string SalaryHeadsNotAllowedMessage = "Salary heads counted as worked apply only to Days Worked or Hours Worked accrual.";

    /// <summary>The selected salary heads, distinct and sorted; empty when none.</summary>
    public IReadOnlyList<int> SalaryHeads => SalaryHeadIds is null ? [] : [.. SalaryHeadIds.Distinct().Order()];

    /// <summary>Value equality, including the salary heads (in any order).</summary>
    public bool SameAs(LeaveTypeRuleDetails other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return this with { SalaryHeadIds = null } == other with { SalaryHeadIds = null } && SalaryHeads.SequenceEqual(other.SalaryHeads);
    }

    /// <summary>Checks the values on their own; checks against the Leave Type and its other rules are separate.</summary>
    public IReadOnlyList<FieldError> Validate()
    {
        var errors = new List<FieldError>();

        ValueRules.Description(errors, nameof(Description), "Deduction Priority Description", Description);

        Required(errors, nameof(ServiceFrom), "Start Period", ServiceFrom);
        Count(errors, nameof(ServiceFrom), "Start Period", ServiceFrom, min: 0);
        Count(errors, nameof(ServiceTo), "End Period", ServiceTo, min: 0);
        if (ServiceFrom is int from && ServiceTo is int to && to < from)
        {
            errors.Add(new(nameof(ServiceTo), "End Period cannot be less than Start Period."));
        }

        Defined(errors, nameof(ServiceUnit), "Period Interval", ServiceUnit);
        Defined(errors, nameof(AccrualInterval), "Accrual Interval", AccrualInterval);

        Required(errors, nameof(AccrualAmount), "Accrual", AccrualAmount);
        Amount(errors, nameof(AccrualAmount), "Accrual", AccrualAmount, decimals: 4, max: MaxAccrualAmount);

        if (AccrualInterval is AccrualInterval interval && Enum.IsDefined(interval))
        {
            if (interval.IsWorkedBased())
            {
                var unit = interval == LeaveTypes.AccrualInterval.HoursWorked ? "hours" : "days";
                if (AccrualPerUnitsWorked is null)
                {
                    errors.Add(new(nameof(AccrualPerUnitsWorked), $"Enter the number of {unit} worked per accrual."));
                }

                Amount(errors, nameof(AccrualPerUnitsWorked), $"Per {unit} worked", AccrualPerUnitsWorked, positive: true);
                if (SalaryHeads.Count == 0)
                {
                    errors.Add(new(nameof(SalaryHeadIds), SalaryHeadsRequiredMessage));
                }
            }
            else
            {
                if (AccrualPerUnitsWorked is not null)
                {
                    errors.Add(new(nameof(AccrualPerUnitsWorked), "Per days/hours worked applies only to Days Worked or Hours Worked accrual."));
                }

                if (SalaryHeads.Count > 0)
                {
                    errors.Add(new(nameof(SalaryHeadIds), SalaryHeadsNotAllowedMessage));
                }
            }
        }

        if (SalaryHeads.Any(id => id <= 0))
        {
            errors.Add(new(nameof(SalaryHeadIds), "A salary head is not valid."));
        }

        Amount(errors, nameof(MaxAccumulation), "Max Accumulation", MaxAccumulation);

        Required(errors, nameof(ForfeitUnusedLeave), "Forfeit Unused Leave", ForfeitUnusedLeave);
        ValidateCarryForward(errors);

        Defined(errors, nameof(PaymentType), "Leave Entitlement", PaymentType);
        Period(errors, StartDate, EndDate, "rule");

        return errors;
    }

    /// <summary>
    /// Carry-forward rules exist only for leave that is forfeited at cycle end: without forfeit the whole balance
    /// carries forward, so Allow Carry Forward is then blank or No (stored as No).
    /// </summary>
    private void ValidateCarryForward(List<FieldError> errors)
    {
        if (ForfeitUnusedLeave == false)
        {
            if (AllowCarryForward == true
                || MaxCarryForward is not null || CarryForwardExpiryDays is not null || CarryForwardBalanceThreshold is not null)
            {
                errors.Add(new(nameof(AllowCarryForward), CarryForwardNeedsForfeitMessage));
            }

            return;
        }

        if (ForfeitUnusedLeave == true)
        {
            Required(errors, nameof(AllowCarryForward), "Allow Carry Forward", AllowCarryForward);
        }

        if (AllowCarryForward == false
            && (MaxCarryForward is not null || CarryForwardExpiryDays is not null || CarryForwardBalanceThreshold is not null))
        {
            errors.Add(new(nameof(AllowCarryForward), "Carry forward limits apply only when carry forward is allowed."));
        }

        Amount(errors, nameof(MaxCarryForward), "Maximum Carry Forward", MaxCarryForward);
        Count(errors, nameof(CarryForwardExpiryDays), "Carry Forward Expiry Period (Days)", CarryForwardExpiryDays, min: 1);
        Amount(errors, nameof(CarryForwardBalanceThreshold), "Carry Forward Balance Threshold", CarryForwardBalanceThreshold);
    }
}
