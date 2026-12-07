using static Platinum.Leave.Domain.Configuration.LeaveTypes.ValueRules;

namespace Platinum.Leave.Domain.Configuration.LeaveTypes;

/// <summary>
/// The user-editable values of a Leave Type header. Inputs that have no default are nullable so a missing value is
/// reported as a field error; a null <see cref="EndDate"/> means open-ended.
/// </summary>
public sealed record LeaveTypeDetails(
    string? Description,
    int? LeaveClassificationId,
    LeaveBaseType? LeaveBaseType,
    bool IncludePublicHolidays,
    BalanceUnit? BalanceUnit,
    int? ApplicableGenderId,
    CycleStartBasis? CycleStartBasis,
    DateOnly? CycleStartDate,
    int? CycleLengthMonths,
    decimal? MaxAccumulation,
    bool DisplayBalanceOnPayslip,
    bool DocumentRequired,
    decimal? DocumentRequiredAfterDays,
    int? DocumentRequiredAfterOccurrences,
    int? DocumentOccurrencePeriodWeeks,
    bool AllowNegativeBalance,
    decimal? NegativeBalanceLimit,
    bool AllowEncashment,
    decimal? MinEncashment,
    decimal? MaxEncashment,
    bool EncashOnTermination,
    DateOnly? StartDate,
    DateOnly? EndDate)
{
    /// <summary>Checks the values on their own; checks against other records (rules, lookups, names) are separate.</summary>
    public IReadOnlyList<FieldError> Validate()
    {
        var errors = new List<FieldError>();

        ValueRules.Description(errors, nameof(Description), "Description", Description);
        Required(errors, nameof(LeaveClassificationId), "Leave Classification", LeaveClassificationId);
        Defined(errors, nameof(LeaveBaseType), "Leave Base Type", LeaveBaseType);
        Defined(errors, nameof(BalanceUnit), "Balance Unit", BalanceUnit);

        if (IncludePublicHolidays && LeaveBaseType != LeaveTypes.LeaveBaseType.CalendarDays)
        {
            errors.Add(new(nameof(IncludePublicHolidays), "Include Public Holidays applies only to Calendar Days."));
        }

        Defined(errors, nameof(CycleStartBasis), "Leave Type Period", CycleStartBasis);
        if (CycleStartBasis == LeaveTypes.CycleStartBasis.FixedDate && CycleStartDate is null)
        {
            errors.Add(new(nameof(CycleStartDate), "Cycle Start Date is required for a fixed-date cycle."));
        }
        else if (CycleStartBasis != LeaveTypes.CycleStartBasis.FixedDate && CycleStartDate is not null)
        {
            errors.Add(new(nameof(CycleStartDate), "Cycle Start Date applies only to a fixed-date cycle."));
        }

        Required(errors, nameof(CycleLengthMonths), "Cycle Length", CycleLengthMonths);
        Count(errors, nameof(CycleLengthMonths), "Cycle Length (Months)", CycleLengthMonths, min: 1);
        if (CycleStartBasis == LeaveTypes.CycleStartBasis.CalendarYear && CycleLengthMonths is int length && length != 12)
        {
            errors.Add(new(nameof(CycleLengthMonths), "A calendar-year cycle is 12 months long."));
        }
        Amount(errors, nameof(MaxAccumulation), "Max Accumulation", MaxAccumulation);

        if (DisplayBalanceOnPayslip && !LeaveClassifications.IsAnnualLeave(LeaveClassificationId))
        {
            errors.Add(new(nameof(DisplayBalanceOnPayslip), "Display Balance on Payslip is available only for Annual Leave."));
        }

        ValidateDocuments(errors);
        ValidateNegativeBalance(errors);
        ValidateEncashment(errors);
        Period(errors, StartDate, EndDate, "Leave Type");

        return errors;
    }

    private void ValidateDocuments(List<FieldError> errors)
    {
        if (!DocumentRequired)
        {
            if (DocumentRequiredAfterDays is not null || DocumentRequiredAfterOccurrences is not null || DocumentOccurrencePeriodWeeks is not null)
            {
                errors.Add(new(nameof(DocumentRequired), "Document thresholds apply only when a document is required."));
            }

            return;
        }

        Amount(errors, nameof(DocumentRequiredAfterDays), "Document Required After (Days)", DocumentRequiredAfterDays, positive: true);
        Count(errors, nameof(DocumentRequiredAfterOccurrences), "Document Required After Occurrences", DocumentRequiredAfterOccurrences, min: 1);
        Count(errors, nameof(DocumentOccurrencePeriodWeeks), "Occurrences Period (Weeks)", DocumentOccurrencePeriodWeeks, min: 1);

        if (DocumentRequiredAfterOccurrences is null && DocumentOccurrencePeriodWeeks is not null)
        {
            errors.Add(new(nameof(DocumentRequiredAfterOccurrences), "Enter the number of occurrences for the occurrences period."));
        }
        else if (DocumentRequiredAfterOccurrences is not null && DocumentOccurrencePeriodWeeks is null)
        {
            errors.Add(new(nameof(DocumentOccurrencePeriodWeeks), "Enter the occurrences period in weeks."));
        }
    }

    private void ValidateNegativeBalance(List<FieldError> errors)
    {
        if (!AllowNegativeBalance && NegativeBalanceLimit is not null)
        {
            errors.Add(new(nameof(NegativeBalanceLimit), "A negative balance limit applies only when negative balances are allowed."));
        }

        Amount(errors, nameof(NegativeBalanceLimit), "Negative Balance Limit", NegativeBalanceLimit);
    }

    private void ValidateEncashment(List<FieldError> errors)
    {
        if (!AllowEncashment && (MinEncashment is not null || MaxEncashment is not null))
        {
            errors.Add(new(nameof(AllowEncashment), "Encashment limits apply only when encashment is allowed."));
        }

        Amount(errors, nameof(MinEncashment), "Minimum Encashment", MinEncashment);
        Amount(errors, nameof(MaxEncashment), "Maximum Encashment", MaxEncashment);

        if (MinEncashment is decimal min && MaxEncashment is decimal max && min > max)
        {
            errors.Add(new(nameof(MaxEncashment), "Maximum Encashment cannot be less than Minimum Encashment."));
        }
    }
}
