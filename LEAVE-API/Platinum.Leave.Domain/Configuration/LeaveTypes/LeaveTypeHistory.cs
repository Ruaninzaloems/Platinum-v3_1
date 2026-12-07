namespace Platinum.Leave.Domain.Configuration.LeaveTypes;

/// <summary>Full snapshot of a Leave Type header after a change (dbo.Leave_TypeHistory).</summary>
public sealed class LeaveTypeHistory
{
    private LeaveTypeHistory()
    {
    }

    public long Id { get; private set; }

    public int LeaveTypeId { get; private set; }

    public ConfigurationChangeType ChangeType { get; private set; }

    public DateOnly EffectiveDate { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public int LeaveClassificationId { get; private set; }

    public LeaveBaseType LeaveBaseType { get; private set; }

    public bool IncludePublicHolidays { get; private set; }

    public BalanceUnit BalanceUnit { get; private set; }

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

    public DateOnly EndDate { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    /// <summary>Snapshot of <paramref name="leaveType"/> as it is now; it must already have its database Id.</summary>
    public static LeaveTypeHistory Capture(
        LeaveType leaveType,
        ConfigurationChangeType changeType,
        DateOnly effectiveDate,
        int changedBy,
        DateTime changedDate)
    {
        ArgumentNullException.ThrowIfNull(leaveType);
        if (leaveType.Id <= 0)
        {
            throw new InvalidOperationException("Save the Leave Type before recording its history.");
        }

        return new LeaveTypeHistory
        {
            LeaveTypeId = leaveType.Id,
            ChangeType = changeType,
            EffectiveDate = effectiveDate,
            Description = leaveType.Description,
            LeaveClassificationId = leaveType.LeaveClassificationId,
            LeaveBaseType = leaveType.LeaveBaseType,
            IncludePublicHolidays = leaveType.IncludePublicHolidays,
            BalanceUnit = leaveType.BalanceUnit,
            ApplicableGenderId = leaveType.ApplicableGenderId,
            CycleStartBasis = leaveType.CycleStartBasis,
            CycleStartDate = leaveType.CycleStartDate,
            CycleLengthMonths = leaveType.CycleLengthMonths,
            MaxAccumulation = leaveType.MaxAccumulation,
            DisplayBalanceOnPayslip = leaveType.DisplayBalanceOnPayslip,
            DocumentRequired = leaveType.DocumentRequired,
            DocumentRequiredAfterDays = leaveType.DocumentRequiredAfterDays,
            DocumentRequiredAfterOccurrences = leaveType.DocumentRequiredAfterOccurrences,
            DocumentOccurrencePeriodWeeks = leaveType.DocumentOccurrencePeriodWeeks,
            AllowNegativeBalance = leaveType.AllowNegativeBalance,
            NegativeBalanceLimit = leaveType.NegativeBalanceLimit,
            AllowEncashment = leaveType.AllowEncashment,
            MinEncashment = leaveType.MinEncashment,
            MaxEncashment = leaveType.MaxEncashment,
            EncashOnTermination = leaveType.EncashOnTermination,
            StartDate = leaveType.StartDate,
            EndDate = leaveType.EndDate,
            ChangedBy = changedBy,
            ChangedDate = changedDate,
        };
    }
}
