namespace Platinum.Leave.Domain.Configuration;

/// <summary>
/// The user-editable values of the Leave Setup page (V3 Business Rules A1).
/// </summary>
/// <param name="AllowPermissionMaintenance">
/// Platinum Leave may grant its own permissions to EMS roles (script 16). While false, permission 3312 counts as not
/// granted for every user, superusers included.
/// </param>
/// <param name="ApprovalReminderAfterDays">V3 "Approval Reminder After (Days)": the first reminder (null or 0 = none).</param>
/// <param name="ApprovalReminderRepeatDays">V3 "Reminder Interval (Days)": days between further reminders (null or 0 = one reminder).</param>
/// <param name="EscalationDurationDays">Days a level may wait before the next level (or Master Approver) is notified (0 = never).</param>
public sealed record LeaveSetupSettings(
    bool EnableLeave,
    DateOnly? LeaveStartDate,
    bool SendEmailNotifications,
    bool SendSmsNotifications,
    int? ApprovalReminderAfterDays,
    int EscalationDurationDays,
    int? NotificationForfeitLeaveDays,
    int PriorFinancialYearProcessingMonths,
    bool AllowPermissionMaintenance = false,
    int? ApprovalReminderRepeatDays = null)
{
    public const int MaxDays = 999;
    public const int MaxPriorFinancialYearProcessingMonths = 2;

    /// <summary>Values shown before the setup has been saved for the first time; they match the column defaults.</summary>
    public static LeaveSetupSettings Default { get; } = new(
        EnableLeave: false,
        LeaveStartDate: null,
        SendEmailNotifications: false,
        SendSmsNotifications: false,
        ApprovalReminderAfterDays: null,
        EscalationDurationDays: 0,
        NotificationForfeitLeaveDays: null,
        PriorFinancialYearProcessingMonths: 0);

    public IReadOnlyList<LeaveSetupValidationError> Validate()
    {
        var errors = new List<LeaveSetupValidationError>();

        if (EnableLeave && LeaveStartDate is null)
        {
            errors.Add(new(nameof(LeaveStartDate), "Leave Start Date is required when leave is enabled."));
        }

        AddDaysError(errors, nameof(ApprovalReminderAfterDays), "Approval Reminder After", ApprovalReminderAfterDays);
        AddDaysError(errors, nameof(ApprovalReminderRepeatDays), "Reminder Interval", ApprovalReminderRepeatDays);
        AddDaysError(errors, nameof(EscalationDurationDays), "Escalation Duration", EscalationDurationDays);
        AddDaysError(errors, nameof(NotificationForfeitLeaveDays), "Notification Forfeit Leave", NotificationForfeitLeaveDays);

        if (PriorFinancialYearProcessingMonths is < 0 or > MaxPriorFinancialYearProcessingMonths)
        {
            errors.Add(new(nameof(PriorFinancialYearProcessingMonths),
                "Prior Financial Year Processing must be Not Allowed, 1 Month or 2 Months."));
        }

        return errors;
    }

    private static void AddDaysError(List<LeaveSetupValidationError> errors, string field, string label, int? days)
    {
        if (days is < 0 or > MaxDays)
        {
            errors.Add(new(field, $"{label} must be between 0 and {MaxDays} days."));
        }
    }
}

public sealed record LeaveSetupValidationError(string Field, string Message);
