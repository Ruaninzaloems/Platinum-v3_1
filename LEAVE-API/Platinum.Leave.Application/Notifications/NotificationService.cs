using System.Globalization;
using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Workspace;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.Notifications;

namespace Platinum.Leave.Application.Notifications;

/// <summary>What one send pass did.</summary>
public sealed record SendSummary(int Sent, int Retrying, int Failed);

/// <summary>
/// Turns the approval log into notifications, adds reminders and escalations for overdue levels, and sends what is
/// due (docs/notifications.md). Every notification is generated once (unique dedupe key) and rendered when generated.
/// <list type="bullet">
/// <item>Employees: email and SMS only while the Leave Setup switches are on, and only through the channels their
/// employee record (payslip setup) allows. No usable address: the row is recorded as Skipped.</item>
/// <item>Approvers, capturers, next-level approvers and the Master Approver: email to the login's address, else the
/// employee record's; always (they are part of the workflow).</item>
/// <item>Holders are resolved when the notification is generated (acting replaces the incumbent); the requester is
/// never asked to approve their own transaction.</item>
/// </list>
/// </summary>
public sealed class NotificationService(
    INotificationStore store,
    INotificationDirectory directory,
    INotificationSubjectReader subjects,
    IApprovalRepository approvals,
    INotificationRoutingSource routing,
    ILeaveSetupRepository setups,
    IEmailSender emailSender,
    ISmsSender smsSender,
    NotificationOptions options,
    TimeProvider timeProvider)
{
    public const int EventBatchSize = 200;
    public const int SendBatchSize = 50;

    /// <summary>A claim older than this is taken to belong to a worker that stopped; the row is sent again.</summary>
    public static readonly TimeSpan StaleClaim = TimeSpan.FromMinutes(30);

    private DateTime UtcNow => timeProvider.GetUtcNow().UtcDateTime;

    // ---- approval events -------------------------------------------------------------------------------------

    /// <summary>
    /// Generates the notifications of the next approval events after the cursor and moves the cursor past them, in one
    /// transaction. Returns how many events were read (0 = up to date, or the cursor row is missing).
    /// </summary>
    public async Task<int> GenerateFromEventsAsync(CancellationToken cancellationToken)
    {
        if (await store.GetCursorAsync(cancellationToken) is not long after)
        {
            return 0;
        }

        var events = await store.GetEventsAfterAsync(after, EventBatchSize, cancellationToken);
        if (events.Count == 0)
        {
            return 0;
        }

        var setup = await setups.GetAsync(cancellationToken);
        var now = UtcNow;
        var batch = new GenerationBatch();
        foreach (var approvalEvent in events)
        {
            if (KindOf(approvalEvent.EventType) is NotificationKind kind)
            {
                await PlanEventAsync(approvalEvent, kind, setup, batch, now, cancellationToken);
            }
        }

        await AddNewAsync(batch, cancellationToken);
        await store.SaveGeneratedAsync(events[^1].Id, now, cancellationToken);
        return events.Count;
    }

    /// <summary>The notification an approval event leads to; null for events nobody is told about.</summary>
    public static NotificationKind? KindOf(ApprovalEventType type) => type switch
    {
        ApprovalEventType.Submitted => NotificationKind.Submitted,
        ApprovalEventType.LevelActivated => NotificationKind.ApprovalRequested,
        ApprovalEventType.TransactionApproved or ApprovalEventType.TransactionApprovedAutomatically => NotificationKind.Approved,
        ApprovalEventType.Declined or ApprovalEventType.MasterApproverDeclined => NotificationKind.Declined,
        ApprovalEventType.Cancelled => NotificationKind.Cancelled,
        _ => null,
    };

    private async Task PlanEventAsync(ApprovalEvent approvalEvent, NotificationKind kind, LeaveSetup? setup, GenerationBatch batch, DateTime now, CancellationToken cancellationToken)
    {
        if (RefOf(approvalEvent) is not { } reference
            || await subjects.GetAsync(reference, cancellationToken) is not { } subject
            || await approvals.GetAsync(approvalEvent.InstanceId, cancellationToken) is not { } run)
        {
            return;
        }

        var trigger = $"EV{approvalEvent.Id.ToString(CultureInfo.InvariantCulture)}";
        // The level within this run (the event belongs to the run, so its level number is unambiguous).
        var step = approvalEvent.LevelNo is byte levelNo ? run.StepAt(levelNo) : null;
        var recipients = new List<Recipient>();
        var employeeIds = new List<int>();
        if (subject.EmployeeId is int employee)
        {
            employeeIds.Add(employee);
        }

        if (approvalEvent.ActorEmployeeId is int actorEmployee)
        {
            employeeIds.Add(actorEmployee);
        }

        IApprovalRoutingData? data = null;
        var approverIds = new List<int>();
        if (kind == NotificationKind.ApprovalRequested)
        {
            // Generated late (worker stopped): a level that has meanwhile been actioned needs no request any more.
            if (step is not { Status: ApprovalStepStatus.Pending })
            {
                return;
            }

            data = await routing.LoadAsync(cancellationToken);
            approverIds.AddRange(HoldersOf(step, data, run.RequesterEmployeeId));
        }
        else if (kind == NotificationKind.Cancelled)
        {
            data = await routing.LoadAsync(cancellationToken);
            approverIds.AddRange(InvolvedApprovers(run, data).Where(id => id != approvalEvent.ActorEmployeeId));
        }

        var userIds = new List<int> { subject.CapturedBy };
        if (approvalEvent.ActorUserId is int actorUser)
        {
            userIds.Add(actorUser);
        }

        var employees = await directory.GetEmployeesAsync([.. employeeIds.Concat(approverIds).Distinct()], cancellationToken);
        var users = await directory.GetUsersAsync([.. userIds.Distinct()], cancellationToken);
        var capturer = users.GetValueOrDefault(subject.CapturedBy);
        var employeeContact = subject.EmployeeId is int id ? employees.GetValueOrDefault(id) : null;

        if (kind != NotificationKind.ApprovalRequested && !reference.IsBatch && subject.EmployeeId is int employeeId)
        {
            recipients.AddRange(EmployeeRecipients(employeeContact, employeeId, setup));
        }

        var capturerIsActor = approvalEvent.ActorUserId == subject.CapturedBy;
        if (kind != NotificationKind.ApprovalRequested && CapturerIsNotified(subject, capturer) && !(capturerIsActor && kind != NotificationKind.Submitted)
            && !(kind == NotificationKind.Submitted && reference.IsBatch))
        {
            var linked = capturer?.EmployeeId is int capturerEmployee ? (await directory.GetEmployeesAsync([capturerEmployee], cancellationToken)).GetValueOrDefault(capturerEmployee) : null;
            recipients.Add(CapturerRecipient(capturer, linked, subject.CapturedBy));
        }

        recipients.AddRange(approverIds.Distinct().Select(approver => ApproverRecipient(NotificationRecipientRole.Approver, employees.GetValueOrDefault(approver), approver)));

        var context = new NotificationContext(
            subject,
            employeeContact,
            capturer?.Name,
            ActorName: approvalEvent.ActorUserId is int actor && users.TryGetValue(actor, out var actorContact)
                ? actorContact.Name
                : approvalEvent.ActorEmployeeId is int actorEmp ? employees.GetValueOrDefault(actorEmp)?.Name : null,
            Comment: approvalEvent.Comment,
            LevelText: step is null ? null : LevelText(run, step));
        batch.Add(trigger, kind, recipients, context, reference, approvalEvent.Id, step?.Id, now);
    }

    /// <summary>Approvers who acted on the run, and the holders of a level that was pending when it was cancelled.</summary>
    private static IEnumerable<int> InvolvedApprovers(ApprovalInstance run, IApprovalRoutingData data)
    {
        foreach (var step in run.Steps)
        {
            if (step.Status == ApprovalStepStatus.Approved && step.ActionedByEmployeeId is int actioned)
            {
                yield return actioned;
            }
            else if (step.Status == ApprovalStepStatus.Withdrawn && step.ActivatedDate is not null)
            {
                foreach (var holder in HoldersOf(step, data, run.RequesterEmployeeId))
                {
                    yield return holder;
                }
            }
        }
    }

    // ---- reminders and escalations ---------------------------------------------------------------------------

    /// <summary>
    /// For every pending level that became actionable: a reminder to its holders once it has waited Approval Reminder
    /// After days, then every Reminder Interval days (only the latest one due is sent, never a backlog); and once, after
    /// Escalation Duration days, an escalation to the holders of the next level, or the Master Approver from the last
    /// level (or when the next level has no holder). Notify only: the level stays with its approvers.
    /// </summary>
    public async Task<int> GenerateRemindersAsync(CancellationToken cancellationToken)
    {
        var setup = await setups.GetAsync(cancellationToken);
        var after = setup?.ApprovalReminderAfterDays ?? 0;
        var repeat = setup?.ApprovalReminderRepeatDays ?? 0;
        var escalateAfter = setup?.EscalationDurationDays ?? 0;
        if (after <= 0 && escalateAfter <= 0)
        {
            return 0;
        }

        var runs = await approvals.GetPendingAsync(cancellationToken);
        var now = UtcNow;
        // Scheme changes have no notifications yet: dbo.Leave_Notification has no SchemeChangeId (script 26 predates them).
        var due = runs
            .Where(run => !run.Subject.IsSchemeChange)
            .Select(run => (Run: run, Step: run.CurrentStep))
            .Where(item => item.Step is { Status: ApprovalStepStatus.Pending, ActivatedDate: not null })
            .Select(item => (item.Run, Step: item.Step!, Days: DaysPending(item.Step!.ActivatedDate!.Value, now)))
            .Where(item => (after > 0 && item.Days >= after) || (escalateAfter > 0 && item.Days >= escalateAfter))
            .ToList();
        if (due.Count == 0)
        {
            return 0;
        }

        var data = await routing.LoadAsync(cancellationToken);
        var batch = new GenerationBatch();
        foreach (var (run, step, days) in due)
        {
            if (await subjects.GetAsync(run.Subject, cancellationToken) is not { } subject)
            {
                continue;
            }

            var current = HoldersOf(step, data, run.RequesterEmployeeId).ToList();
            var escalationTo = new List<int>();
            var escalationRole = NotificationRecipientRole.NextLevelApprover;
            var escalate = escalateAfter > 0 && days >= escalateAfter;
            if (escalate)
            {
                var next = run.StepAt(step.LevelNo + 1);
                escalationTo = next is { IsRouted: true } ? [.. HoldersOf(next, data, run.RequesterEmployeeId)] : [];
                if (escalationTo.Count == 0)
                {
                    escalationRole = NotificationRecipientRole.MasterApprover;
                    if (data.MasterApproverPositionId is int master
                        && data.HolderOf(master, data.Today).EmployeeId is int masterHolder && masterHolder != run.RequesterEmployeeId)
                    {
                        escalationTo.Add(masterHolder);
                    }
                }
            }

            var wanted = current.Concat(escalationTo).ToList();
            if (subject.EmployeeId is int subjectEmployee)
            {
                wanted.Add(subjectEmployee);
            }

            var employees = await directory.GetEmployeesAsync([.. wanted.Distinct()], cancellationToken);
            var capturer = (await directory.GetUsersAsync([subject.CapturedBy], cancellationToken)).GetValueOrDefault(subject.CapturedBy);
            var context = new NotificationContext(
                subject,
                subject.EmployeeId is int employeeId ? employees.GetValueOrDefault(employeeId) : null,
                capturer?.Name,
                LevelText: LevelText(run, step),
                PendingWith: string.Join("; ", step.Positions.Select(p => WorkspaceService.PositionLabel(p.PositionDescription, p.PositionId))),
                DaysPending: days);
            var stepKey = step.Id.ToString(CultureInfo.InvariantCulture);

            if (after > 0 && days >= after)
            {
                var number = ReminderNumber(days, after, repeat).ToString(CultureInfo.InvariantCulture);
                batch.Add($"RM{stepKey}:{number}", NotificationKind.Reminder,
                    [.. current.Select(holder => ApproverRecipient(NotificationRecipientRole.Approver, employees.GetValueOrDefault(holder), holder))],
                    context, run.Subject, null, step.Id, now);
            }

            if (escalate)
            {
                List<Recipient> recipients = escalationTo.Count > 0
                    ? [.. escalationTo.Select(holder => ApproverRecipient(escalationRole, employees.GetValueOrDefault(holder), holder))]
                    : [new Recipient(NotificationRecipientRole.MasterApprover, NotificationChannel.Email, null, null, null, null,
                        "No next-level approver and no Master Approver holder to escalate to.")];
                batch.Add($"ES{stepKey}", NotificationKind.Escalation, recipients, context, run.Subject, null, step.Id, now);
            }
        }

        var added = await AddNewAsync(batch, cancellationToken);
        await store.SaveGeneratedAsync(null, now, cancellationToken);
        return added;
    }

    /// <summary>Whole days since the level became actionable.</summary>
    public static int DaysPending(DateTime activatedUtc, DateTime nowUtc) => (int)Math.Floor((nowUtc - activatedUtc).TotalDays);

    /// <summary>1 at Approval Reminder After days, then +1 every Reminder Interval days (always 1 without an interval).</summary>
    public static int ReminderNumber(int daysPending, int afterDays, int repeatDays) =>
        repeatDays > 0 ? 1 + ((daysPending - afterDays) / repeatDays) : 1;

    // ---- sending ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Sends the due notifications of the channels that may be sent (see <see cref="NotificationOptions.MaySendTo"/>):
    /// each is claimed with a conditional update, sent (to the redirect address when one is set) and recorded.
    /// </summary>
    public async Task<SendSummary> SendDueAsync(CancellationToken cancellationToken)
    {
        var channels = new[] { NotificationChannel.Email, NotificationChannel.Sms }.Where(options.MaySendTo).ToList();
        if (channels.Count == 0)
        {
            return new SendSummary(0, 0, 0);
        }

        var now = UtcNow;
        var sent = 0;
        var retrying = 0;
        var failed = 0;
        foreach (var id in await store.GetDueAsync(now, now - StaleClaim, channels, SendBatchSize, cancellationToken))
        {
            now = UtcNow;
            if (!await store.TryClaimAsync(id, now, now - StaleClaim, cancellationToken)
                || await store.GetAsync(id, cancellationToken) is not { Address: { } address } notification)
            {
                continue;
            }

            var redirect = notification.Channel == NotificationChannel.Email ? options.RedirectEmailTo?.Trim() : options.RedirectSmsTo?.Trim();
            var redirected = !string.IsNullOrEmpty(redirect);
            var target = redirected ? redirect! : address;
            DeliveryResult result;
            try
            {
                result = notification.Channel == NotificationChannel.Email
                    ? await emailSender.SendAsync(
                        target,
                        redirected ? null : notification.RecipientName,
                        redirected ? $"[TEST for {address}] {notification.Subject}" : notification.Subject,
                        notification.Body,
                        redirected,
                        cancellationToken)
                    : NotificationAddresses.Cell(target) is not { } cell
                        ? DeliveryResult.GiveUp($"'{target}' is not a valid South African cell number.")
                        : await smsSender.SendAsync(cell, redirected ? $"[TEST for {address}] {notification.Body}" : notification.Body, options.SmsTestMode, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                result = DeliveryResult.Retry(exception.Message);
            }

            now = UtcNow;
            if (result.Delivered)
            {
                notification.MarkSent(target, now);
                sent++;
            }
            else
            {
                notification.MarkFailed(result.Error ?? "Not delivered.", result.Permanent, now);
                if (notification.Status == NotificationStatus.Failed)
                {
                    failed++;
                }
                else
                {
                    retrying++;
                }
            }

            await store.SaveAsync(cancellationToken);
        }

        return new SendSummary(sent, retrying, failed);
    }

    // ---- recipients ------------------------------------------------------------------------------------------

    /// <param name="Address">Null when skipped.</param>
    /// <param name="SkipReason">Why nothing is sent; null when it is sent.</param>
    private sealed record Recipient(
        NotificationRecipientRole Role,
        NotificationChannel Channel,
        int? EmployeeId,
        int? UserId,
        string? Name,
        string? Address,
        string? SkipReason);

    /// <summary>The employee, through the channels the Leave Setup switches on and their record (payslip setup) allows.</summary>
    private static IEnumerable<Recipient> EmployeeRecipients(EmployeeContact? contact, int employeeId, LeaveSetup? setup)
    {
        if (setup?.SendEmailNotifications == true)
        {
            yield return EmployeeChannel(NotificationChannel.Email, contact, employeeId);
        }

        if (setup?.SendSmsNotifications == true)
        {
            yield return EmployeeChannel(NotificationChannel.Sms, contact, employeeId);
        }
    }

    private static Recipient EmployeeChannel(NotificationChannel channel, EmployeeContact? contact, int employeeId)
    {
        var email = channel == NotificationChannel.Email;
        if (contact is null)
        {
            return new Recipient(NotificationRecipientRole.Employee, channel, employeeId, null, null, null, "The employee was not found.");
        }

        if (!contact.Methods.HasFlag(email ? CommunicationMethods.Email : CommunicationMethods.Sms))
        {
            return new Recipient(NotificationRecipientRole.Employee, channel, employeeId, null, contact.Name, null,
                $"{(email ? "Email" : "SMS")} is not a method of communication on the employee record.");
        }

        var address = email ? NotificationAddresses.Email(contact.EmailAddress) : NotificationAddresses.Cell(contact.CellNumber);
        return new Recipient(NotificationRecipientRole.Employee, channel, employeeId, null, contact.Name, address,
            address is null ? $"The employee record has no valid {(email ? "email address" : "cell number")}." : null);
    }

    private static Recipient ApproverRecipient(NotificationRecipientRole role, EmployeeContact? contact, int employeeId)
    {
        var address = NotificationAddresses.Email(contact?.UserEmail) ?? NotificationAddresses.Email(contact?.EmailAddress);
        return new Recipient(role, NotificationChannel.Email, employeeId, null, contact?.Name, address,
            address is null ? "No valid email address on the login or the employee record." : null);
    }

    private static Recipient CapturerRecipient(UserContact? user, EmployeeContact? linkedEmployee, int userId)
    {
        var address = NotificationAddresses.Email(user?.Email) ?? NotificationAddresses.Email(linkedEmployee?.EmailAddress);
        return new Recipient(NotificationRecipientRole.Capturer, NotificationChannel.Email, null, userId, user?.Name, address,
            address is null ? "No valid email address on the capturer's login or employee record." : null);
    }

    /// <summary>The capturer is told when they captured it for someone else (HR, adjustments, uploads), not their own leave.</summary>
    private static bool CapturerIsNotified(NotificationSubject subject, UserContact? capturer) =>
        subject.CapturedOnBehalf && subject.CapturedBy > 0 && (capturer?.EmployeeId is null || capturer.EmployeeId != subject.EmployeeId);

    /// <summary>The holders of the level's positions today (acting replaces the incumbent), never the requester.</summary>
    private static IEnumerable<int> HoldersOf(ApprovalStep step, IApprovalRoutingData data, int? requester) =>
        step.Positions
            .Select(position => data.HolderOf(position.PositionId, data.Today).EmployeeId)
            .OfType<int>()
            .Where(holder => holder != requester)
            .Distinct();

    private static string LevelText(ApprovalInstance run, ApprovalStep step)
    {
        var label = WorkspaceService.LevelLabel(run, step);
        return label.Length == 0 ? label : char.ToUpperInvariant(label[0]) + label[1..];
    }

    private static ApprovalSubjectRef? RefOf(ApprovalEvent approvalEvent) =>
        approvalEvent.TransactionType switch
        {
            Domain.ApprovalWorkflows.ApprovalTransactionType.CaptureLeave or Domain.ApprovalWorkflows.ApprovalTransactionType.SelfService
                when approvalEvent.LeaveRequestId is int request => new ApprovalSubjectRef(approvalEvent.TransactionType, request),
            Domain.ApprovalWorkflows.ApprovalTransactionType.Adjustment or Domain.ApprovalWorkflows.ApprovalTransactionType.Encashment
                or Domain.ApprovalWorkflows.ApprovalTransactionType.OpeningBalance
                when approvalEvent.LeaveAdjustmentId is int adjustment => new ApprovalSubjectRef(approvalEvent.TransactionType, adjustment),
            Domain.ApprovalWorkflows.ApprovalTransactionType.BulkUpload
                when approvalEvent.UploadBatchId is int batchId => new ApprovalSubjectRef(approvalEvent.TransactionType, batchId),
            _ => null,
        };

    // ---- generation ------------------------------------------------------------------------------------------

    private async Task<int> AddNewAsync(GenerationBatch batch, CancellationToken cancellationToken)
    {
        if (batch.Notifications.Count == 0)
        {
            return 0;
        }

        var existing = await store.GetExistingKeysAsync([.. batch.Notifications.Select(n => n.DedupeKey)], cancellationToken);
        var added = 0;
        foreach (var notification in batch.Notifications.Where(n => !existing.Contains(n.DedupeKey)))
        {
            store.Add(notification);
            added++;
        }

        return added;
    }

    /// <summary>The notifications of one pass; one per dedupe key, and one per address and channel within a trigger.</summary>
    private sealed class GenerationBatch
    {
        private readonly HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);

        public List<LeaveNotification> Notifications { get; } = [];

        public void Add(
            string trigger,
            NotificationKind kind,
            IEnumerable<Recipient> recipients,
            NotificationContext context,
            ApprovalSubjectRef reference,
            long? eventId,
            int? stepId,
            DateTime now)
        {
            var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var recipient in recipients)
            {
                if (recipient.Address is { } address && !addresses.Add($"{(byte)recipient.Channel}:{address}"))
                {
                    continue; // the same person in two roles (e.g. capturer and approver): told once
                }

                var who = recipient.EmployeeId is int employee ? $"E{employee.ToString(CultureInfo.InvariantCulture)}"
                    : recipient.UserId is int user ? $"U{user.ToString(CultureInfo.InvariantCulture)}" : "none";
                var key = $"{trigger}:{(byte)kind}:{(byte)recipient.Channel}:{(byte)recipient.Role}:{who}";
                if (!keys.Add(key))
                {
                    continue;
                }

                var message = NotificationComposer.Compose(kind, recipient.Channel, recipient.Role, recipient.Name, context);
                Notifications.Add(LeaveNotification.Create(
                    key,
                    kind,
                    recipient.Channel,
                    recipient.Role,
                    recipient.EmployeeId,
                    recipient.UserId,
                    recipient.Name,
                    recipient.Address,
                    recipient.SkipReason,
                    message.Subject,
                    message.Body,
                    reference,
                    eventId,
                    stepId,
                    now));
            }
        }
    }
}
