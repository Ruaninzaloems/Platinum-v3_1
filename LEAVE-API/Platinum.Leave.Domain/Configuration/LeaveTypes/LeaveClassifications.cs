namespace Platinum.Leave.Domain.Configuration.LeaveTypes;

/// <summary>Rules tied to a Const_LeaveClassification_sys row.</summary>
public static class LeaveClassifications
{
    /// <summary>
    /// "Annual Leave" in the seeded EMS system table; EMS code relies on the same ID
    /// (e.g. Payroll_Provision_Leave_Calculate_Rpt_Results_sp filters LeaveClassificationID in (1)).
    /// </summary>
    public const int AnnualLeaveId = 1;

    public static bool IsAnnualLeave(int? classificationId) => classificationId == AnnualLeaveId;

    /// <summary>
    /// V3 Leave Entitlement Defaults: Annual Leave rules start as Full Pay with Commitment selected (users may change
    /// both); other classifications get no defaults.
    /// </summary>
    public static LeaveTypeRuleDefaults RuleDefaults(int classificationId) =>
        IsAnnualLeave(classificationId)
            ? new LeaveTypeRuleDefaults(PaymentType.FullPay, Commitment: true)
            : new LeaveTypeRuleDefaults(PaymentType: null, Commitment: false);
}

public sealed record LeaveTypeRuleDefaults(PaymentType? PaymentType, bool Commitment);
