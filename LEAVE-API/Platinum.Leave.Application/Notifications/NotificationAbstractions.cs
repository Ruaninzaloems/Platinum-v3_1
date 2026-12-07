using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.BulkUploads;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.Notifications;

namespace Platinum.Leave.Application.Notifications;

/// <summary>
/// Configuration section "Notifications" (docs/notifications.md). Off by default. Outside Production nothing is sent
/// to real recipients unless <see cref="RedirectEmailTo"/> / <see cref="RedirectSmsTo"/> redirect it or
/// <see cref="AllowRealRecipients"/> is set; pending rows then simply wait.
/// </summary>
public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    /// <summary>Runs the notification worker: generates notifications and sends them.</summary>
    public bool Enabled { get; set; }

    public int IntervalMinutes { get; set; } = 1;

    /// <summary>How often reminders and escalations are looked for.</summary>
    public int ReminderCheckMinutes { get; set; } = 15;

    /// <summary>Sends every email to this address instead (the original recipient is named in the subject).</summary>
    public string? RedirectEmailTo { get; set; }

    /// <summary>Sends every SMS to this cell number instead (the original recipient is named in the text).</summary>
    public string? RedirectSmsTo { get; set; }

    /// <summary>Outside Production: allows sending to the real recipients without a redirect.</summary>
    public bool AllowRealRecipients { get; set; }

    /// <summary>SMSPortal test mode: the gateway accepts the message but sends nothing and charges nothing.</summary>
    public bool SmsTestMode { get; set; }

    /// <summary>Set at startup from the host environment.</summary>
    public bool IsProductionEnvironment { get; set; }

    public bool MaySendTo(NotificationChannel channel) =>
        IsProductionEnvironment || AllowRealRecipients
        || !string.IsNullOrWhiteSpace(channel == NotificationChannel.Email ? RedirectEmailTo : RedirectSmsTo);
}

/// <summary>dbo.Leave_Notification and dbo.Leave_NotificationCursor, plus the approval log they are generated from.</summary>
public interface INotificationStore
{
    /// <summary>The last approval event already turned into notifications; null when the cursor row is missing.</summary>
    Task<long?> GetCursorAsync(CancellationToken cancellationToken);

    /// <summary>Approval events after <paramref name="afterId"/>, oldest first.</summary>
    Task<IReadOnlyList<ApprovalEvent>> GetEventsAfterAsync(long afterId, int take, CancellationToken cancellationToken);

    /// <summary>Which of these dedupe keys already exist.</summary>
    Task<IReadOnlySet<string>> GetExistingKeysAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken);

    void Add(LeaveNotification notification);

    /// <summary>Saves the added notifications and (when given) moves the cursor, in one transaction.</summary>
    Task SaveGeneratedAsync(long? newCursor, DateTime now, CancellationToken cancellationToken);

    /// <summary>
    /// Pending rows of these channels due now, and Sending rows whose claim is older than <paramref name="staleBefore"/>;
    /// oldest first.
    /// </summary>
    Task<IReadOnlyList<long>> GetDueAsync(DateTime now, DateTime staleBefore, IReadOnlyCollection<NotificationChannel> channels, int take, CancellationToken cancellationToken);

    /// <summary>Marks the row Sending if it is still due (one conditional update); false when another worker has it.</summary>
    Task<bool> TryClaimAsync(long id, DateTime now, DateTime staleBefore, CancellationToken cancellationToken);

    /// <summary>The row, tracked for <see cref="SaveAsync"/>.</summary>
    Task<LeaveNotification?> GetAsync(long id, CancellationToken cancellationToken);

    Task SaveAsync(CancellationToken cancellationToken);
}

/// <summary>An employee as notifications need them (dbo.Payroll_Employee and the user linked to it).</summary>
/// <param name="Number">Employee_ID padded to eight digits, as EMS reports show it.</param>
/// <param name="EmailAddress">Payroll_Employee.EmailAddress (the payslip email).</param>
/// <param name="CellNumber">Payroll_Employee.CellNumber (the payslip SMS number).</param>
/// <param name="UserEmail">User_UserDetail.eMail of an enabled login linked to the employee (EmpID).</param>
public sealed record EmployeeContact(
    int Id,
    string Name,
    string Number,
    CommunicationMethods Methods,
    string? EmailAddress,
    string? CellNumber,
    string? UserEmail);

/// <param name="Email">User_UserDetail.eMail.</param>
/// <param name="EmployeeId">User_UserDetail.EmpID, when the user is an employee.</param>
public sealed record UserContact(int UserId, string Name, string? Email, int? EmployeeId);

/// <summary>Who is who: employees and users with their addresses (read-only).</summary>
public interface INotificationDirectory
{
    Task<IReadOnlyDictionary<int, EmployeeContact>> GetEmployeesAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<int, UserContact>> GetUsersAsync(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken);
}

/// <summary>The transaction a notification is about, with what its templates show.</summary>
/// <param name="Units">Requests: the total units; adjustments: the signed units (negative = debit).</param>
/// <param name="StartDate">Requests: the first leave date; adjustments: the effective date.</param>
/// <param name="EndDate">Requests only.</param>
/// <param name="Reason">Requests: the leave reason; adjustments: the reason.</param>
/// <param name="CapturedOnBehalf">Captured by HR (or uploaded), not by the employee.</param>
/// <param name="CapturedBy">User_UserDetail.User_ID of the capturer (or uploader).</param>
public sealed record NotificationSubject(
    ApprovalSubjectRef Ref,
    int? EmployeeId,
    string? LeaveType,
    DateOnly? StartDate,
    DateOnly? EndDate,
    decimal? Units,
    BalanceUnit? Unit,
    LeaveAdjustmentType? AdjustmentType,
    string? Reason,
    bool CapturedOnBehalf,
    int CapturedBy,
    UploadBatchType? BatchType = null,
    int? BatchLineCount = null,
    string? BatchFileName = null);

public interface INotificationSubjectReader
{
    /// <summary>Null when the transaction does not exist (or is of a type notifications do not cover).</summary>
    Task<NotificationSubject?> GetAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken);
}

/// <summary>The outcome of one delivery attempt.</summary>
/// <param name="Permanent">Retrying cannot help (e.g. the address was rejected).</param>
public sealed record DeliveryResult(bool Delivered, string? Error, bool Permanent)
{
    public static DeliveryResult Ok { get; } = new(true, null, false);

    public static DeliveryResult Retry(string error) => new(false, error, false);

    public static DeliveryResult GiveUp(string error) => new(false, error, true);
}

/// <summary>Sends email by SMTP with the EMS settings (AAAA_ConfigSettings Smtp*).</summary>
public interface IEmailSender
{
    /// <param name="isRedirected">Test mail: EMS's EmailBccAddresses is not added.</param>
    Task<DeliveryResult> SendAsync(string recipient, string? recipientName, string subject, string htmlBody, bool isRedirected, CancellationToken cancellationToken);
}

/// <summary>Sends SMS through SMSPortal with the EMS settings (AAAA_ConfigSettings SmsPortal*).</summary>
public interface ISmsSender
{
    /// <param name="recipient">The cell number in international format without '+', e.g. 27821234567.</param>
    Task<DeliveryResult> SendAsync(string recipient, string text, bool testMode, CancellationToken cancellationToken);
}

/// <summary>The positions, holders and Master Approver that notifications resolve recipients from (today's).</summary>
public interface INotificationRoutingSource
{
    Task<IApprovalRoutingData> LoadAsync(CancellationToken cancellationToken);
}

/// <summary>Today's routing data from the approval configuration (<see cref="ApprovalRouting.ApprovalRoutingDataLoader"/>).</summary>
public sealed class NotificationRoutingSource(ApprovalRouting.ApprovalRoutingDataLoader loader) : INotificationRoutingSource
{
    public async Task<IApprovalRoutingData> LoadAsync(CancellationToken cancellationToken) => await loader.LoadAsync([], cancellationToken);
}
