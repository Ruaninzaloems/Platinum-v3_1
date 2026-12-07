using System.Globalization;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Application.Configuration.LeaveTypes;

/// <summary>Display text for Leave Type values, shared by the history view and the exports.</summary>
public static class LeaveTypeLabels
{
    public static string Of(LeaveBaseType value) => value switch
    {
        LeaveBaseType.WorkingDays => "Working Days",
        LeaveBaseType.CalendarDays => "Calendar Days",
        _ => Unknown(value),
    };

    public static string Of(BalanceUnit value) => value switch
    {
        BalanceUnit.Days => "Days",
        BalanceUnit.Hours => "Hours",
        _ => Unknown(value),
    };

    public static string Of(CycleStartBasis value) => value switch
    {
        CycleStartBasis.FixedDate => "Fixed Date",
        CycleStartBasis.EmployeeStartDate => "Employee Start Date",
        CycleStartBasis.CalendarYear => "Calendar Year",
        _ => Unknown(value),
    };

    public static string Of(ServiceUnit value) => value switch
    {
        ServiceUnit.Months => "Months",
        ServiceUnit.Years => "Years",
        _ => Unknown(value),
    };

    public static string Of(AccrualInterval value) => value switch
    {
        AccrualInterval.OnceOff => "Once-off",
        AccrualInterval.Yearly => "Yearly",
        AccrualInterval.Monthly => "Monthly",
        AccrualInterval.DaysWorked => "Days Worked",
        AccrualInterval.HoursWorked => "Hours Worked",
        _ => Unknown(value),
    };

    public static string Of(PaymentType value) => value switch
    {
        PaymentType.FullPay => "Full Pay",
        PaymentType.HalfPay => "Half Pay",
        PaymentType.NoPay => "No Pay",
        _ => Unknown(value),
    };

    public static string Of(ConfigurationChangeType value) => value switch
    {
        ConfigurationChangeType.Created => "Created",
        ConfigurationChangeType.Updated => "Updated",
        ConfigurationChangeType.Deleted => "Deleted",
        ConfigurationChangeType.Migrated => "Migrated",
        _ => Unknown(value),
    };

    public static string YesNo(bool value) => value ? "Yes" : "No";

    public static string Date(DateOnly value) => value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string? Date(DateOnly? value) => value is DateOnly date ? Date(date) : null;

    /// <summary>End date, or "Open-ended" for the 9999-12-31 sentinel.</summary>
    public static string EndDate(DateOnly value) => value == ValueRules.OpenEndDate ? "Open-ended" : Date(value);

    /// <summary>Plain number without trailing zeros (e.g. 1.33, 16, 0.6667).</summary>
    public static string Number(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    public static string? Number(decimal? value) => value is decimal number ? Number(number) : null;

    public static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    /// <summary>"days" / "hours", for amounts measured in a Leave Type's balance unit.</summary>
    public static string UnitWord(BalanceUnit unit) => unit == BalanceUnit.Hours ? "hours" : "days";

    /// <summary>The unit of the "per X worked" divisor, which follows the interval rather than the balance unit.</summary>
    public static string WorkedUnitWord(AccrualInterval interval) => interval == AccrualInterval.HoursWorked ? "hours" : "days";

    private static string Unknown<T>(T value)
        where T : struct, Enum => Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
}
