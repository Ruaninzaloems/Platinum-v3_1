namespace Platinum.Leave.Domain.Configuration;

/// <summary>
/// Global settings of the leave module (V3 Business Rules A1). Stored as a single row.
/// </summary>
public sealed class LeaveSetup
{
    private LeaveSetup()
    {
    }

    public int Id { get; private set; }

    public bool EnableLeave { get; private set; }

    /// <summary>Accrual start date and opening-balance take-on date for all leave types.</summary>
    public DateOnly? LeaveStartDate { get; private set; }

    public bool SendEmailNotifications { get; private set; }

    public bool SendSmsNotifications { get; private set; }

    /// <summary>Days a submitted transaction may remain unapproved before the pending approver is reminded (optional).</summary>
    public int? ApprovalReminderAfterDays { get; private set; }

    /// <summary>Days between further reminders after the first (optional; V3 "Reminder Interval").</summary>
    public int? ApprovalReminderRepeatDays { get; private set; }

    public int EscalationDurationDays { get; private set; }

    /// <summary>Days before the forfeit date that the dashboard forfeit notification is shown.</summary>
    public int? NotificationForfeitLeaveDays { get; private set; }

    /// <summary>Months after financial year end that prior-year leave may still be processed (0 = not allowed).</summary>
    public int PriorFinancialYearProcessingMonths { get; private set; }

    /// <summary>Platinum Leave may grant its own permissions to roles (see <see cref="LeaveSetupSettings"/>).</summary>
    public bool AllowPermissionMaintenance { get; private set; }

    /// <summary>
    /// dbo.Payroll_Position.Position_ID of the single Leave Master Approver position (null = none). The authority belongs
    /// to the position: its incumbent, or an active acting employee instead. Changes are recorded in
    /// dbo.Leave_MasterApproverHistory.
    /// </summary>
    public int? MasterApproverPositionId { get; private set; }

    /// <summary>Sets the Master Approver position; returns the previous one.</summary>
    public int? ChangeMasterApprover(int? positionId)
    {
        var previous = MasterApproverPositionId;
        MasterApproverPositionId = positionId;
        return previous;
    }

    /// <summary>User_UserDetail.User_ID of the user who first saved the setup.</summary>
    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    /// <summary>User_UserDetail.User_ID of the user who last saved the setup.</summary>
    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    public LeaveSetupSettings Settings => new(
        EnableLeave,
        LeaveStartDate,
        SendEmailNotifications,
        SendSmsNotifications,
        ApprovalReminderAfterDays,
        EscalationDurationDays,
        NotificationForfeitLeaveDays,
        PriorFinancialYearProcessingMonths,
        AllowPermissionMaintenance,
        ApprovalReminderRepeatDays);

    public static LeaveSetup Create(LeaveSetupSettings settings, int createdBy, DateTime utcNow)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(createdBy);

        var setup = new LeaveSetup { CreatedBy = createdBy, CreatedDate = utcNow };
        setup.Apply(settings);
        return setup;
    }

    public void Update(LeaveSetupSettings settings, int modifiedBy, DateTime utcNow)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(modifiedBy);

        Apply(settings);
        ModifiedBy = modifiedBy;
        ModifiedDate = utcNow;
    }

    private void Apply(LeaveSetupSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var errors = settings.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors.Select(e => e.Message)), nameof(settings));
        }

        EnableLeave = settings.EnableLeave;
        LeaveStartDate = settings.LeaveStartDate;
        SendEmailNotifications = settings.SendEmailNotifications;
        SendSmsNotifications = settings.SendSmsNotifications;
        ApprovalReminderAfterDays = settings.ApprovalReminderAfterDays;
        ApprovalReminderRepeatDays = settings.ApprovalReminderRepeatDays;
        EscalationDurationDays = settings.EscalationDurationDays;
        NotificationForfeitLeaveDays = settings.NotificationForfeitLeaveDays;
        PriorFinancialYearProcessingMonths = settings.PriorFinancialYearProcessingMonths;
        AllowPermissionMaintenance = settings.AllowPermissionMaintenance;
    }
}
