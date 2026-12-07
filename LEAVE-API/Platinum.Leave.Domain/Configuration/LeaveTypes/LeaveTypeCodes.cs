namespace Platinum.Leave.Domain.Configuration.LeaveTypes;

// Stored as tinyint codes; the numeric values match the CHECK constraints on dbo.Leave_Type / dbo.Leave_TypeRule.

/// <summary>V3 "Leave Base Type": how leave days are counted when leave is taken.</summary>
public enum LeaveBaseType : byte
{
    WorkingDays = 1,
    CalendarDays = 2,
}

/// <summary>Unit of every balance-related amount on a Leave Type and its rules.</summary>
public enum BalanceUnit : byte
{
    Days = 1,
    Hours = 2,
}

/// <summary>V3 "Leave Type Period" (renamed legacy Cycle Start Date); codes follow legacy Const_CyclePeriod_sys.</summary>
public enum CycleStartBasis : byte
{
    FixedDate = 1,
    EmployeeStartDate = 2,
    CalendarYear = 3,
}

/// <summary>Unit of a rule's Start/End service period (V3 "Period Interval").</summary>
public enum ServiceUnit : byte
{
    Months = 1,
    Years = 2,
}

public enum AccrualInterval : byte
{
    OnceOff = 1,
    Yearly = 2,
    Monthly = 3,
    DaysWorked = 4,
    HoursWorked = 5,
}

/// <summary>V3 "Leave Entitlement". Codes match legacy Const_LeaveTypeDetails.LeavePayout (AddLeaveTypeDetail.aspx.cs).</summary>
public enum PaymentType : byte
{
    FullPay = 1,
    HalfPay = 2,
    NoPay = 3,
}

/// <summary>Kind of change recorded in the Leave Type and rule history tables.</summary>
public enum ConfigurationChangeType : byte
{
    Created = 1,
    Updated = 2,
    Deleted = 3,
    Migrated = 4,
}

public static class AccrualIntervals
{
    /// <summary>Intervals that accrue "1 for every X days/hours worked" and therefore need a divisor.</summary>
    public static bool IsWorkedBased(this AccrualInterval interval) =>
        interval is AccrualInterval.DaysWorked or AccrualInterval.HoursWorked;
}
