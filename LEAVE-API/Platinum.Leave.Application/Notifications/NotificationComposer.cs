using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text;
using Platinum.Leave.Domain.BulkUploads;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.Notifications;

namespace Platinum.Leave.Application.Notifications;

/// <summary>Everything a template may show besides the transaction itself.</summary>
/// <param name="ActorName">Who approved, declined or cancelled it.</param>
/// <param name="Comment">The decline or cancellation reason.</param>
/// <param name="LevelText">"Level 1 of 2" for approver, reminder and escalation messages.</param>
/// <param name="PendingWith">Escalation: the positions of the overdue level.</param>
/// <param name="DaysPending">Reminder and escalation: whole days the level has been waiting.</param>
public sealed record NotificationContext(
    NotificationSubject Subject,
    EmployeeContact? Employee,
    string? CapturedByName,
    string? ActorName = null,
    string? Comment = null,
    string? LevelText = null,
    string? PendingWith = null,
    int? DaysPending = null);

/// <summary>The rendered message: a subject and an HTML body (email) or the text (SMS).</summary>
public sealed record ComposedMessage(string Subject, string Body);

/// <summary>
/// The email and SMS wording (V3 spec, Email and SMS Notification Rules 51-73). Emails are simple HTML with a table of
/// the transaction's details; SMS is one short line for the employee. There is no link to the system (agreed).
/// </summary>
public static class NotificationComposer
{
    private const string DateFormat = "dd/MM/yyyy";

    public static ComposedMessage Compose(
        NotificationKind kind,
        NotificationChannel channel,
        NotificationRecipientRole role,
        string? recipientName,
        NotificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var noun = Noun(context.Subject);
        var subject = SubjectLine(kind, role, noun, context.Subject.Ref.DocumentNumber);
        return channel == NotificationChannel.Sms
            ? new ComposedMessage(subject, SmsText(kind, noun, context))
            : new ComposedMessage(subject, EmailBody(kind, role, noun, recipientName, context));
    }

    /// <summary>"Leave Request", "Leave Adjustment", "Opening Balance", "Leave Encashment" or "Bulk Upload".</summary>
    public static string Noun(NotificationSubject subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (subject.Ref.IsBatch)
        {
            return "Bulk Upload";
        }

        if (subject.Ref.IsRequest)
        {
            return "Leave Request";
        }

        return subject.AdjustmentType switch
        {
            LeaveAdjustmentType.OpeningBalance => "Opening Balance",
            LeaveAdjustmentType.Encashment => "Leave Encashment",
            _ => "Leave Adjustment",
        };
    }

    private static string SubjectLine(NotificationKind kind, NotificationRecipientRole role, string noun, string document) => kind switch
    {
        NotificationKind.Submitted when noun is "Leave Request" => $"{noun} Submitted – {document}",
        NotificationKind.Submitted => $"{noun} Created – {document}",
        NotificationKind.ApprovalRequested => $"{noun} Awaiting Your Approval – {document}",
        NotificationKind.Approved => $"{noun} Approved – {document}",
        NotificationKind.Declined => $"{noun} Declined – {document}",
        NotificationKind.Cancelled => $"{noun} Cancelled – {document}",
        NotificationKind.Reminder => $"Reminder: {noun} Pending Approval – {document}",
        NotificationKind.Escalation when role == NotificationRecipientRole.MasterApprover => $"Escalation (Master Approver): {noun} Pending Approval – {document}",
        NotificationKind.Escalation => $"Escalation: {noun} Pending Approval – {document}",
        _ => $"{noun} – {document}",
    };

    // ---- email ------------------------------------------------------------------------------------------------

    private static string EmailBody(NotificationKind kind, NotificationRecipientRole role, string noun, string? recipientName, NotificationContext context)
    {
        var lower = noun.ToLowerInvariant();
        var subject = context.Subject;
        var forEmployee = role == NotificationRecipientRole.Employee;
        var employeeName = context.Employee?.Name ?? "the employee";
        var (intro, closing) = kind switch
        {
            NotificationKind.Submitted when forEmployee && subject.Ref.IsRequest =>
                ("Your leave request has been successfully submitted.", "You will be notified once the request has been approved or declined."),
            NotificationKind.Submitted when forEmployee =>
                ($"A {lower} has been captured for you and submitted for approval.", "You will be notified once it has been approved or declined."),
            NotificationKind.Submitted =>
                ($"The {lower} you captured for {employeeName} has been submitted for approval.", "You will be notified once it has been approved or declined."),
            NotificationKind.ApprovalRequested when subject.Ref.IsBatch =>
                ("A bulk upload has been submitted for your approval.", "Please review and action the upload in Platinum Leave."),
            NotificationKind.ApprovalRequested =>
                ($"A {lower} has been submitted for your approval.", $"Please review and action the {lower} in Platinum Leave."),
            NotificationKind.Approved when forEmployee =>
                ($"Your {lower} has been approved.", "Your leave balance has been updated accordingly."),
            NotificationKind.Approved when subject.Ref.IsBatch =>
                ("The bulk upload you submitted has been approved.", "Its transactions have been posted."),
            NotificationKind.Approved =>
                ($"The {lower} you captured for {employeeName} has been approved.", "The leave balance has been updated accordingly."),
            NotificationKind.Declined when forEmployee =>
                ($"Your {lower} has been declined.", null),
            NotificationKind.Declined when subject.Ref.IsBatch =>
                ("The bulk upload you submitted has been declined.", null),
            NotificationKind.Declined =>
                ($"The {lower} you captured for {employeeName} has been declined.", null),
            NotificationKind.Cancelled =>
                ($"The following {lower} has been cancelled.", null),
            NotificationKind.Reminder =>
                ($"The following {lower} is pending your approval.", "Please action this request as soon as possible."),
            NotificationKind.Escalation when role == NotificationRecipientRole.MasterApprover =>
                ($"The following {lower} has not been actioned within the escalation period. It is escalated to you as the Leave Master Approver.",
                 "It still waits for the current approver; you may follow it up or act on it as Master Approver."),
            NotificationKind.Escalation =>
                ($"The following {lower} has not been actioned within the escalation period. It is escalated to you as the next approver.",
                 "It still waits for the current approver; please follow it up. You will be asked to approve it once the current level has been approved."),
            _ => ($"Notification about {lower} {subject.Ref.DocumentNumber}.", null),
        };

        var html = new StringBuilder();
        html.Append("<div style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#1f2937\">");
        html.Append("<p>Dear ").Append(Encode(string.IsNullOrWhiteSpace(recipientName) ? "Colleague" : recipientName)).Append(",</p>");
        html.Append("<p>").Append(Encode(intro)).Append("</p>");
        if (forEmployee && subject.CapturedOnBehalf && !subject.Ref.IsBatch && !string.IsNullOrWhiteSpace(context.CapturedByName))
        {
            html.Append("<p>This ").Append(Encode(lower)).Append(" was captured on your behalf by ").Append(Encode(context.CapturedByName)).Append(".</p>");
        }

        html.Append("<table style=\"border-collapse:collapse;margin:8px 0 12px\">");
        foreach (var (label, value) in Rows(kind, role, context))
        {
            html.Append("<tr><td style=\"padding:3px 16px 3px 0;color:#6b7280;vertical-align:top\">").Append(Encode(label))
                .Append("</td><td style=\"padding:3px 0;font-weight:600\">").Append(Encode(value)).Append("</td></tr>");
        }

        html.Append("</table>");
        if (closing is not null)
        {
            html.Append("<p>").Append(Encode(closing)).Append("</p>");
        }

        html.Append("<p style=\"color:#6b7280;font-size:12px\">This is an automated message from Platinum Leave. Please do not reply to this email.</p>");
        html.Append("</div>");
        return html.ToString();
    }

    /// <summary>The detail rows of an email, in the spec's order.</summary>
    public static IReadOnlyList<(string Label, string Value)> Rows(NotificationKind kind, NotificationRecipientRole role, NotificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var subject = context.Subject;
        var rows = new List<(string, string)> { ("Document Number", subject.Ref.DocumentNumber) };
        if (subject.Ref.IsBatch)
        {
            rows.Add(("Upload", BatchLabel(subject.BatchType)));
            AddIf(rows, "File", subject.BatchFileName);
            if (subject.BatchLineCount is int lines)
            {
                rows.Add(("Transactions", lines.ToString(CultureInfo.InvariantCulture)));
            }
        }
        else
        {
            if (context.Employee is { } employee)
            {
                rows.Add(("Employee", employee.Name));
                rows.Add(("Employee Number", employee.Number));
            }

            AddIf(rows, "Leave Type", subject.LeaveType);
            if (subject.Ref.IsRequest)
            {
                AddIf(rows, "Start Date", subject.StartDate?.ToString(DateFormat, CultureInfo.InvariantCulture));
                AddIf(rows, "End Date", subject.EndDate?.ToString(DateFormat, CultureInfo.InvariantCulture));
                AddIf(rows, UnitLabel(subject.Unit), FormatUnits(subject.Units));
                // The leave reason is shown to approvers (V3: "Reason for Leave (if captured)").
                if (role is not NotificationRecipientRole.Employee)
                {
                    AddIf(rows, "Reason for Leave", subject.Reason);
                }
            }
            else
            {
                rows.Add(("Adjustment", subject.Units < 0 ? "Debit" : "Credit"));
                AddIf(rows, UnitLabel(subject.Unit), FormatUnits(subject.Units is decimal units ? Math.Abs(units) : null));
                AddIf(rows, "Effective Date", subject.StartDate?.ToString(DateFormat, CultureInfo.InvariantCulture));
                AddIf(rows, "Reason", subject.Reason);
            }
        }

        rows.Add(("Status", StatusText(kind)));
        AddIf(rows, subject.Ref.IsBatch ? "Uploaded By" : "Captured By", context.CapturedByName);
        AddIf(rows, "Approval Level", kind is NotificationKind.ApprovalRequested or NotificationKind.Reminder or NotificationKind.Escalation ? context.LevelText : null);
        if (kind == NotificationKind.Escalation)
        {
            AddIf(rows, "Pending With", context.PendingWith);
        }

        if (kind is NotificationKind.Reminder or NotificationKind.Escalation && context.DaysPending is int days)
        {
            rows.Add(("Days Pending", days.ToString(CultureInfo.InvariantCulture)));
        }

        AddIf(rows, kind switch
        {
            NotificationKind.Approved => "Approved By",
            NotificationKind.Declined => "Declined By",
            NotificationKind.Cancelled => "Cancelled By",
            _ => "Actioned By",
        }, kind is NotificationKind.Approved or NotificationKind.Declined or NotificationKind.Cancelled ? context.ActorName : null);
        AddIf(rows, kind switch
        {
            NotificationKind.Declined => "Decline Reason",
            NotificationKind.Cancelled => "Cancellation Reason",
            _ => "Comments",
        }, kind is NotificationKind.Approved or NotificationKind.Declined or NotificationKind.Cancelled ? context.Comment : null);
        return rows;
    }

    // ---- SMS --------------------------------------------------------------------------------------------------

    private static string SmsText(NotificationKind kind, string noun, NotificationContext context)
    {
        var subject = context.Subject;
        var what = subject.Ref.IsRequest
            ? $"{subject.LeaveType} {subject.StartDate?.ToString(DateFormat, CultureInfo.InvariantCulture)}-{subject.EndDate?.ToString(DateFormat, CultureInfo.InvariantCulture)}, {FormatUnits(subject.Units)} {UnitWord(subject.Unit)}"
            : $"{subject.LeaveType}, {(subject.Units < 0 ? "debit" : "credit")} {FormatUnits(subject.Units is decimal units ? Math.Abs(units) : null)} {UnitWord(subject.Unit)}";
        var outcome = kind switch
        {
            NotificationKind.Submitted => "was submitted for approval",
            NotificationKind.Approved => "has been approved",
            NotificationKind.Declined => "has been declined",
            NotificationKind.Cancelled => "has been cancelled",
            _ => "was updated",
        };
        return $"Platinum Leave: your {noun.ToLowerInvariant()} {subject.Ref.DocumentNumber} ({what}) {outcome}.";
    }

    // ---- helpers ----------------------------------------------------------------------------------------------

    private static string StatusText(NotificationKind kind) => kind switch
    {
        NotificationKind.Approved => "Approved",
        NotificationKind.Declined => "Declined",
        NotificationKind.Cancelled => "Cancelled",
        _ => "Pending Approval",
    };

    private static string BatchLabel(UploadBatchType? type) => type switch
    {
        UploadBatchType.LeaveRequests => "Leave Requests",
        UploadBatchType.OpeningBalances => "Opening Balances",
        UploadBatchType.Adjustments => "Leave Adjustments",
        UploadBatchType.Encashments => "Leave Encashments",
        _ => "Transactions",
    };

    private static string UnitLabel(BalanceUnit? unit) => unit == BalanceUnit.Hours ? "Number of Hours" : "Number of Days";

    private static string UnitWord(BalanceUnit? unit) => unit == BalanceUnit.Hours ? "hours" : "days";

    private static string? FormatUnits(decimal? units) => units?.ToString("0.##", CultureInfo.InvariantCulture);

    private static void AddIf(List<(string, string)> rows, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            rows.Add((label, value.Trim()));
        }
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}

/// <summary>Address checks and normalisation.</summary>
public static class NotificationAddresses
{
    /// <summary>The trimmed address when it is a single plausible email address; otherwise null.</summary>
    public static string? Email(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Contains(' ', StringComparison.Ordinal) || trimmed.Contains(';', StringComparison.Ordinal)
            || trimmed.Contains(',', StringComparison.Ordinal) || !MailAddress.TryCreate(trimmed, out var parsed)
            || !string.Equals(parsed.Address, trimmed, StringComparison.OrdinalIgnoreCase) || !parsed.Host.Contains('.', StringComparison.Ordinal))
        {
            return null;
        }

        return trimmed;
    }

    /// <summary>
    /// A South African cell number in international format without '+' (27XXXXXXXXX): "082 123 4567", "+27 82…" and
    /// "0027…" are accepted; anything else (landlines are not checked) returns null.
    /// </summary>
    public static string? Cell(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var digits = new string([.. value.Where(char.IsAsciiDigit)]);
        if (value.TrimStart().StartsWith('+'))
        {
            digits = digits.StartsWith("27", StringComparison.Ordinal) ? digits : string.Empty;
        }
        else if (digits.StartsWith("0027", StringComparison.Ordinal))
        {
            digits = digits[2..];
        }
        else if (digits.Length == 10 && digits[0] == '0')
        {
            digits = "27" + digits[1..];
        }

        return digits.Length == 11 && digits.StartsWith("27", StringComparison.Ordinal) && digits[2] is >= '6' and <= '8' ? digits : null;
    }
}
