using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Api.Endpoints;

// JSON contracts of /api/leave/types. Enums travel as their names; dates as yyyy-MM-dd; a null endDate means open-ended.
// "version" is the optimistic-concurrency token returned with each record and sent back with updates and deletes.

/// <summary>Leave Type header values; <see cref="Version"/> is required for updates and ignored on create.</summary>
internal sealed record LeaveTypeRequest(
    long? Version,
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
    public LeaveTypeDetails ToDetails() => new(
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
        EndDate);
}

/// <summary>Deduction-priority rule values; the priority itself is assigned by the server.</summary>
internal sealed record LeaveTypeRuleRequest(
    long? Version,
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
    IReadOnlyList<int>? SalaryHeadIds)
{
    public LeaveTypeRuleDetails ToDetails() => new(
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
        EndDate,
        SalaryHeadIds);
}

internal sealed record LeaveTypeListItem(
    int Id,
    string Description,
    int LeaveClassificationId,
    string? LeaveClassification,
    LeaveBaseType LeaveBaseType,
    BalanceUnit BalanceUnit,
    DateOnly StartDate,
    DateOnly? EndDate,
    int RuleCount,
    bool IsActive)
{
    public static LeaveTypeListItem From(LeaveTypeSummary summary, DateOnly today) => new(
        summary.Id,
        summary.Description,
        summary.LeaveClassificationId,
        summary.LeaveClassification,
        summary.LeaveBaseType,
        summary.BalanceUnit,
        summary.StartDate,
        summary.EndDate == ValueRules.OpenEndDate ? null : summary.EndDate,
        summary.RuleCount,
        summary.StartDate <= today && today <= summary.EndDate);
}

internal sealed record LeaveTypeLookupsResponse(IReadOnlyList<LookupItem> LeaveClassifications, IReadOnlyList<LookupItem> Genders, IReadOnlyList<LookupItem> SalaryHeads);

internal sealed record LeaveTypeRuleResponse(
    int Id,
    long Version,
    int DeductionPriority,
    string Description,
    int ServiceFrom,
    int? ServiceTo,
    ServiceUnit ServiceUnit,
    AccrualInterval AccrualInterval,
    decimal AccrualAmount,
    decimal? AccrualPerUnitsWorked,
    decimal? MaxAccumulation,
    bool ProRataAccrual,
    bool ProRataOnTermination,
    bool AllowCarryForward,
    decimal? MaxCarryForward,
    int? CarryForwardExpiryDays,
    decimal? CarryForwardBalanceThreshold,
    bool ForfeitUnusedLeave,
    PaymentType PaymentType,
    bool Commitment,
    DateOnly StartDate,
    DateOnly? EndDate,
    IReadOnlyList<int> SalaryHeadIds)
{
    public static LeaveTypeRuleResponse From(LeaveTypeRule rule) => new(
        rule.Id,
        rule.Version,
        rule.DeductionPriority,
        rule.Description,
        rule.ServiceFrom,
        rule.ServiceTo,
        rule.ServiceUnit,
        rule.AccrualInterval,
        rule.AccrualAmount,
        rule.AccrualPerUnitsWorked,
        rule.MaxAccumulation,
        rule.ProRataAccrual,
        rule.ProRataOnTermination,
        rule.AllowCarryForward,
        rule.MaxCarryForward,
        rule.CarryForwardExpiryDays,
        rule.CarryForwardBalanceThreshold,
        rule.ForfeitUnusedLeave,
        rule.PaymentType,
        rule.Commitment,
        rule.StartDate,
        rule.IsOpenEnded ? null : rule.EndDate,
        rule.SalaryHeadIds);
}

/// <param name="Today">The effective date the server records for changes made now.</param>
/// <param name="RuleDefaults">Initial values for a new rule (Annual Leave: Full Pay with Commitment).</param>
/// <param name="BalanceUnitLocked">True once balances or transactions exist; the unit can then no longer change.</param>
internal sealed record LeaveTypeResponse(
    int Id,
    long Version,
    string Description,
    int LeaveClassificationId,
    LeaveBaseType LeaveBaseType,
    bool IncludePublicHolidays,
    BalanceUnit BalanceUnit,
    int? ApplicableGenderId,
    CycleStartBasis CycleStartBasis,
    DateOnly? CycleStartDate,
    int CycleLengthMonths,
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
    DateOnly StartDate,
    DateOnly? EndDate,
    IReadOnlyList<LeaveTypeRuleResponse> Rules,
    int NextDeductionPriority,
    LeaveTypeRuleDefaults RuleDefaults,
    bool BalanceUnitLocked,
    DateOnly Today,
    int CreatedBy,
    string? CreatedByName,
    DateTime CreatedDate,
    int? ModifiedBy,
    string? ModifiedByName,
    DateTime? ModifiedDate)
{
    public static async Task<LeaveTypeResponse> FromAsync(
        LeaveType type,
        LeaveTypeService service,
        IUserDirectory users,
        CancellationToken cancellationToken)
    {
        var names = await users.GetDisplayNamesAsync(new[] { type.CreatedBy, type.ModifiedBy }.OfType<int>(), cancellationToken);
        string? NameOf(int? userId) => userId is int id ? names.GetValueOrDefault(id) : null;

        return new LeaveTypeResponse(
            type.Id,
            type.Version,
            type.Description,
            type.LeaveClassificationId,
            type.LeaveBaseType,
            type.IncludePublicHolidays,
            type.BalanceUnit,
            type.ApplicableGenderId,
            type.CycleStartBasis,
            type.CycleStartDate,
            type.CycleLengthMonths,
            type.MaxAccumulation,
            type.DisplayBalanceOnPayslip,
            type.DocumentRequired,
            type.DocumentRequiredAfterDays,
            type.DocumentRequiredAfterOccurrences,
            type.DocumentOccurrencePeriodWeeks,
            type.AllowNegativeBalance,
            type.NegativeBalanceLimit,
            type.AllowEncashment,
            type.MinEncashment,
            type.MaxEncashment,
            type.EncashOnTermination,
            type.StartDate,
            type.EndDate == ValueRules.OpenEndDate ? null : type.EndDate,
            [.. type.Rules.OrderBy(rule => rule.DeductionPriority).ThenBy(rule => rule.StartDate).Select(LeaveTypeRuleResponse.From)],
            type.NextDeductionPriority,
            LeaveClassifications.RuleDefaults(type.LeaveClassificationId),
            await service.IsBalanceUnitLockedAsync(type.Id, cancellationToken),
            service.Today,
            type.CreatedBy,
            NameOf(type.CreatedBy),
            type.CreatedDate,
            type.ModifiedBy,
            NameOf(type.ModifiedBy),
            type.ModifiedDate);
    }
}
