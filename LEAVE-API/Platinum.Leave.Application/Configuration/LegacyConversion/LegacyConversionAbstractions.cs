namespace Platinum.Leave.Application.Configuration.LegacyConversion;

/// <summary>
/// Reads the legacy EMS leave configuration (read-only) and tells whether V2 configuration already exists. The legacy
/// tables are never changed.
/// </summary>
public interface ILegacyConversionStore
{
    Task<LegacyLeaveConfiguration> ReadLegacyAsync(CancellationToken cancellationToken);

    /// <summary>True when any V2 Leave Type or Leave Scheme exists (the conversion runs only once, into an empty V2).</summary>
    Task<bool> V2ConfigurationExistsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Each employee's legacy scheme, dbo.Payroll_Employee.LeaveSchemeID (a Const_LeaveScheme id; 0 or null = none).
    /// Read only for the employee conversion; V2 otherwise never reads this column.
    /// </summary>
    Task<IReadOnlyDictionary<int, int?>> ReadEmployeeSchemesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Every employee's legacy balance per legacy Leave Type at the close of the day before <paramref name="openingDate"/>,
    /// calculated like dbo.Payroll_LeaveRegister_Legacy (see <see cref="LegacyBalance"/>). Read only: the procedure itself
    /// is never called, because it updates dbo.Payroll_EmployeeCalander first.
    /// </summary>
    Task<IReadOnlyList<LegacyBalance>> ReadBalancesAsync(DateOnly openingDate, CancellationToken cancellationToken);

    /// <summary>
    /// The live V2 opening balances (draft, submitted, approved or with a cancellation requested): one employee may have
    /// only one per rule, as the opening-balance capture checks one by one.
    /// </summary>
    Task<IReadOnlyList<ExistingOpeningBalance>> ReadLiveOpeningBalancesAsync(CancellationToken cancellationToken);
}

/// <param name="DocumentNumber">LA-{id}.</param>
public sealed record ExistingOpeningBalance(int EmployeeId, int LeaveTypeRuleId, string DocumentNumber);

/// <summary>
/// A legacy balance from dbo.Payroll_EmployeeLeaveTransactions (Approved, Enabled), dated before the opening date.
/// <see cref="RegisterUnits"/> follows the Leave Register: a single-day row counts on its date; a multi-day row (leave
/// taken) is spread over the employee's calendar days in its range that are working days (Shift 1) and not public
/// holidays, at ROUND(-ABS(Value) / NumberOfDaysRequested, 2) a day, and only days before the opening date count.
/// <see cref="StartDateUnits"/> is the plain sum by StartDate, to show where the two differ.
/// <see cref="LeaveClassificationId"/> is the legacy Leave Type's (Const_LeaveType) for the register's gender filter.
/// </summary>
public sealed record LegacyBalance(
    int EmployeeId,
    int LegacyLeaveTypeId,
    decimal RegisterUnits,
    decimal StartDateUnits,
    int? LeaveClassificationId);

/// <summary>
/// The legacy EMS leave configuration. Legacy naming is confusing: an Absence Type (Const_AbsenceType) is what V2 calls
/// a Leave Type, and its prioritised legacy Leave Types (Payroll_AbsencePriority → Const_LeaveType with their
/// Const_LeaveTypeDetails) are V2's deduction-priority rules. Scheme links (Const_LeaveSchemeTypeDetails.LeaveTypeId)
/// hold Absence Type ids. Every column is nullable here because EMS databases differ.
/// </summary>
public sealed record LegacyLeaveConfiguration(
    IReadOnlyList<LegacyAbsenceType> AbsenceTypes,
    IReadOnlyList<LegacyAbsencePriority> Priorities,
    IReadOnlyList<LegacyLeaveType> LeaveTypes,
    IReadOnlyList<LegacyLeaveTypeDetail> Details,
    IReadOnlyList<LegacyLeaveScheme> Schemes,
    IReadOnlyList<LegacySchemeLink> SchemeLinks);

/// <summary>dbo.Const_AbsenceType. <see cref="LeaveBase"/>: 1 Working Days, 2 Calendar Days (often 0 = not set).</summary>
public sealed record LegacyAbsenceType(
    int Id,
    string? Name,
    int? LeaveClassificationId,
    int? LeaveBase,
    DateOnly? StartDate,
    DateOnly? EndDate);

/// <summary>dbo.Payroll_AbsencePriority: legacy Leave Type <see cref="LeaveTypeId"/> is deducted in <see cref="DeductionOrder"/>.</summary>
public sealed record LegacyAbsencePriority(
    int Id,
    int? AbsenceTypeId,
    int? LeaveTypeId,
    int? DeductionOrder,
    DateOnly? StartDate,
    DateOnly? EndDate);

/// <summary>
/// dbo.Const_LeaveType (the header of a V2 rule). <see cref="CycleStartBasis"/> is CyclePeriodIDStart (1 Fixed,
/// 2 Employee Joining Date, 3 Calendar Year, as Const_CyclePeriod_sys); <see cref="CycleLengthMonths"/> is CycleEnd.
/// </summary>
public sealed record LegacyLeaveType(
    int Id,
    string? Description,
    string? ShortName,
    bool? Enabled,
    DateOnly? StartDate,
    DateOnly? EndDate,
    int? CycleStartBasis,
    DateOnly? CycleStartDate,
    int? CycleLengthMonths,
    bool? NegativeBalanceAllowed,
    int? NegativeBalanceLimit,
    bool? AllowEncashment,
    int? MinEncashment,
    int? MaxEncashment,
    bool? EncashOnTermination,
    bool? BalanceOnPayslip);

/// <summary>
/// dbo.Const_LeaveTypeDetails (the accrual values of a V2 rule). Codes, from the EMS AddLeaveTypeDetail page:
/// PeriodIndicator 1 Months, 2 Years; AccrualInterval ("AccrualInverval") 1 Once-off, 2 Yearly, 3 Monthly, 4 Days
/// worked; LeavePayout 1 Full Pay, 2 Half Pay, 3 No Pay. ExtensionDays carries forfeited leave over for X days.
/// </summary>
public sealed record LegacyLeaveTypeDetail(
    int Id,
    int? LeaveTypeId,
    int? SequenceNo,
    bool? Enabled,
    decimal? AccrualDays,
    int? MaxAccumulation,
    bool? Forfeit,
    int? ExtensionDays,
    bool? Commitment,
    int? BalanceForAdditionalLeave,
    int? AdditionalLeave,
    int? LeavePayout,
    int? CompulsoryDays,
    int? PeriodStart,
    int? PeriodEnd,
    int? PeriodIndicator,
    int? AccrualInterval,
    int? NoOfDays,
    DateOnly? StartDate,
    DateOnly? EndDate);

/// <summary>dbo.Const_LeaveScheme. Employee Type and Subtype are not converted (V2 schemes do not have them).</summary>
public sealed record LegacyLeaveScheme(
    int Id,
    string? Name,
    bool? Enabled,
    DateOnly? StartDate,
    DateOnly? EndDate,
    int? ConditionOfServiceId);

/// <summary>dbo.Const_LeaveSchemeTypeDetails: <see cref="AbsenceTypeId"/> is the LeaveTypeId column (an Absence Type id).</summary>
public sealed record LegacySchemeLink(int Id, int? SchemeId, int? AbsenceTypeId, bool? Enabled);
