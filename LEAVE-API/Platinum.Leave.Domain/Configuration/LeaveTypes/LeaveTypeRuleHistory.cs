namespace Platinum.Leave.Domain.Configuration.LeaveTypes;

/// <summary>
/// Full snapshot of a deduction-priority rule after a change (dbo.Leave_TypeRuleHistory), including the parent's
/// BalanceUnit at that time. For a deletion the snapshot holds the values the rule had when it was deleted.
/// </summary>
public sealed class LeaveTypeRuleHistory
{
    private LeaveTypeRuleHistory()
    {
    }

    public long Id { get; private set; }

    /// <summary>No foreign key, so the history survives the rule's deletion.</summary>
    public int LeaveTypeRuleId { get; private set; }

    public int LeaveTypeId { get; private set; }

    public ConfigurationChangeType ChangeType { get; private set; }

    public DateOnly EffectiveDate { get; private set; }

    public int DeductionPriority { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public int ServiceFrom { get; private set; }

    public int? ServiceTo { get; private set; }

    public ServiceUnit ServiceUnit { get; private set; }

    public AccrualInterval AccrualInterval { get; private set; }

    public BalanceUnit BalanceUnit { get; private set; }

    public decimal AccrualAmount { get; private set; }

    public decimal? AccrualPerUnitsWorked { get; private set; }

    public decimal? MaxAccumulation { get; private set; }

    public bool ProRataAccrual { get; private set; }

    public bool ProRataOnTermination { get; private set; }

    public bool AllowCarryForward { get; private set; }

    public decimal? MaxCarryForward { get; private set; }

    public int? CarryForwardExpiryDays { get; private set; }

    public decimal? CarryForwardBalanceThreshold { get; private set; }

    public bool ForfeitUnusedLeave { get; private set; }

    public PaymentType PaymentType { get; private set; }

    public bool Commitment { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    /// <summary>The salary heads counted as worked after the change, as sorted comma-separated ids ("1,251"); null when none.</summary>
    public string? SalaryHeadIds { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    /// <summary>Snapshot of <paramref name="rule"/> with its parent's balance unit; the rule must already have its database Id.</summary>
    public static LeaveTypeRuleHistory Capture(
        LeaveTypeRule rule,
        BalanceUnit balanceUnit,
        ConfigurationChangeType changeType,
        DateOnly effectiveDate,
        int changedBy,
        DateTime changedDate)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Id <= 0)
        {
            throw new InvalidOperationException("Save the rule before recording its history.");
        }

        return new LeaveTypeRuleHistory
        {
            LeaveTypeRuleId = rule.Id,
            LeaveTypeId = rule.LeaveTypeId,
            ChangeType = changeType,
            EffectiveDate = effectiveDate,
            DeductionPriority = rule.DeductionPriority,
            Description = rule.Description,
            ServiceFrom = rule.ServiceFrom,
            ServiceTo = rule.ServiceTo,
            ServiceUnit = rule.ServiceUnit,
            AccrualInterval = rule.AccrualInterval,
            BalanceUnit = balanceUnit,
            AccrualAmount = rule.AccrualAmount,
            AccrualPerUnitsWorked = rule.AccrualPerUnitsWorked,
            MaxAccumulation = rule.MaxAccumulation,
            ProRataAccrual = rule.ProRataAccrual,
            ProRataOnTermination = rule.ProRataOnTermination,
            AllowCarryForward = rule.AllowCarryForward,
            MaxCarryForward = rule.MaxCarryForward,
            CarryForwardExpiryDays = rule.CarryForwardExpiryDays,
            CarryForwardBalanceThreshold = rule.CarryForwardBalanceThreshold,
            ForfeitUnusedLeave = rule.ForfeitUnusedLeave,
            PaymentType = rule.PaymentType,
            Commitment = rule.Commitment,
            StartDate = rule.StartDate,
            EndDate = rule.EndDate,
            SalaryHeadIds = rule.SalaryHeads.Count == 0 ? null : string.Join(',', rule.SalaryHeadIds),
            ChangedBy = changedBy,
            ChangedDate = changedDate,
        };
    }
}
