namespace Platinum.Leave.Domain.Configuration.LeaveTypes;

/// <summary>
/// A deduction-priority rule of a Leave Type (dbo.Leave_TypeRule). Edited in place so its Id stays stable for the
/// balances and transactions that will reference it.
/// </summary>
public sealed class LeaveTypeRule
{
    private readonly List<LeaveTypeRuleSalaryHead> salaryHeads = [];

    private LeaveTypeRule()
    {
    }

    public int Id { get; private set; }

    public int LeaveTypeId { get; private set; }

    /// <summary>System-assigned order in which balances are deducted (1 first).</summary>
    public int DeductionPriority { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public int ServiceFrom { get; private set; }

    public int? ServiceTo { get; private set; }

    public ServiceUnit ServiceUnit { get; private set; }

    public AccrualInterval AccrualInterval { get; private set; }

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

    /// <summary><see cref="ValueRules.OpenEndDate"/> when open-ended.</summary>
    public DateOnly EndDate { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    /// <summary>Days and Hours Worked rules: the salary heads counted as worked (C2).</summary>
    public IReadOnlyCollection<LeaveTypeRuleSalaryHead> SalaryHeads => salaryHeads;

    /// <summary>The ids of <see cref="SalaryHeads"/>, sorted.</summary>
    public IReadOnlyList<int> SalaryHeadIds => [.. salaryHeads.Select(head => head.SalaryHeadId).Order()];

    public bool IsOpenEnded => EndDate == ValueRules.OpenEndDate;

    public long Version => AuditStamp.Version(CreatedDate, ModifiedDate);

    public LeaveTypeRuleDetails Details => new(
        Description,
        ServiceFrom,
        ServiceTo,
        ServiceUnit,
        AccrualInterval,
        AccrualAmount,
        AccrualPerUnitsWorked,
        MaxAccumulation,
        ProRataAccrual,
        ProRataOnTermination,
        AllowCarryForward,
        MaxCarryForward,
        CarryForwardExpiryDays,
        CarryForwardBalanceThreshold,
        ForfeitUnusedLeave,
        PaymentType,
        Commitment,
        StartDate,
        IsOpenEnded ? null : EndDate,
        salaryHeads.Count == 0 ? null : SalaryHeadIds);

    internal static LeaveTypeRule Create(int leaveTypeId, int deductionPriority, LeaveTypeRuleDetails details, int userId, DateTime now)
    {
        var rule = new LeaveTypeRule
        {
            LeaveTypeId = leaveTypeId,
            DeductionPriority = deductionPriority,
            CreatedBy = userId,
            CreatedDate = now,
        };
        rule.Apply(details, userId, now);
        return rule;
    }

    /// <summary>Applies validated values; returns false (and changes nothing) when they equal the stored ones.</summary>
    internal bool Update(LeaveTypeRuleDetails details, int userId, DateTime now)
    {
        if (Normalize(details).SameAs(Details))
        {
            return false;
        }

        Apply(details, userId, now);
        ModifiedBy = userId;
        ModifiedDate = AuditStamp.Next(now, ModifiedDate ?? CreatedDate);
        return true;
    }

    internal static LeaveTypeRuleDetails Normalize(LeaveTypeRuleDetails details) => details with
    {
        Description = details.Description?.Trim(),
        EndDate = details.EndDate == ValueRules.OpenEndDate ? null : details.EndDate,

        // A Max Accumulation of 0 means no limit, the same as blank (accrual design B5): store it as blank. A Maximum
        // Carry Forward of 0 is kept: it means carry nothing forward (C4).
        MaxAccumulation = details.MaxAccumulation == 0m ? null : details.MaxAccumulation,
        SalaryHeadIds = details.SalaryHeads.Count == 0 ? null : details.SalaryHeads,
    };

    /// <summary>True when this rule's validity period overlaps [start, end] (both inclusive).</summary>
    internal bool Overlaps(DateOnly start, DateOnly end) => StartDate <= end && start <= EndDate;

    private void Apply(LeaveTypeRuleDetails details, int userId, DateTime now)
    {
        details = Normalize(details);

        // Kept heads keep their row (and who added them); only the difference is added or removed.
        var selected = details.SalaryHeads;
        salaryHeads.RemoveAll(head => !selected.Contains(head.SalaryHeadId));
        foreach (var id in selected.Where(id => salaryHeads.All(head => head.SalaryHeadId != id)))
        {
            salaryHeads.Add(LeaveTypeRuleSalaryHead.Create(id, userId, now));
        }

        Description = details.Description!;
        ServiceFrom = details.ServiceFrom!.Value;
        ServiceTo = details.ServiceTo;
        ServiceUnit = details.ServiceUnit!.Value;
        AccrualInterval = details.AccrualInterval!.Value;
        AccrualAmount = details.AccrualAmount!.Value;
        AccrualPerUnitsWorked = details.AccrualPerUnitsWorked;
        MaxAccumulation = details.MaxAccumulation;
        ProRataAccrual = details.ProRataAccrual;
        ProRataOnTermination = details.ProRataOnTermination;
        AllowCarryForward = details.AllowCarryForward ?? false;
        MaxCarryForward = details.MaxCarryForward;
        CarryForwardExpiryDays = details.CarryForwardExpiryDays;
        CarryForwardBalanceThreshold = details.CarryForwardBalanceThreshold;
        ForfeitUnusedLeave = details.ForfeitUnusedLeave!.Value;
        PaymentType = details.PaymentType!.Value;
        Commitment = details.Commitment;
        StartDate = details.StartDate!.Value;
        EndDate = details.EndDate ?? ValueRules.OpenEndDate;
    }
}
