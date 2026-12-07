using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveDays;

namespace Platinum.Leave.Domain.LeaveRequests;

// Codes are stored as tinyint; the values match the CHECK constraints in docs/database/05-leave-requests-and-ledger.sql.

/// <summary>Where a request was captured.</summary>
public enum LeaveRequestSource : byte
{
    /// <summary>Capture Leave (HR): captured on the employee's behalf.</summary>
    Hr = 1,

    /// <summary>Request Leave (Self-Service): the employee's own request.</summary>
    SelfService = 2,

    BulkUpload = 3,
}

public enum LeaveRequestStatus : byte
{
    Draft = 1,
    Submitted = 2,
    Approved = 3,
    Declined = 4,
    Cancelled = 5,
    CancellationRequested = 6,
}

public enum LeaveRequestChangeType : byte
{
    Created = 1,
    Updated = 2,
    Submitted = 3,
    Approved = 4,
    Declined = 5,
    Cancelled = 6,
    CancellationRequested = 7,
    CancellationDeclined = 8,
}

/// <summary>The values a capturer enters. Which employee and which source are fixed when the request is created.</summary>
public sealed record LeaveRequestDetails(
    int? LeaveTypeId,
    DateOnly? StartDate,
    DateOnly? EndDate,
    bool FirstDayIsHalfDay,
    bool LastDayIsHalfDay,
    int? LeaveReasonId,
    string? ManualDocumentNumber,
    string? Notes)
{
    public const int ManualDocumentNumberMaxLength = 40;
    public const int NotesMaxLength = 1000;
    /// <summary>V3: Reason for Cancellation, max 100 characters (the column holds 500).</summary>
    public const int CancellationReasonMaxLength = 100;

    public string? TrimmedManualDocumentNumber => string.IsNullOrWhiteSpace(ManualDocumentNumber) ? null : ManualDocumentNumber.Trim();

    public string? TrimmedNotes => string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();

    /// <summary>The dates as a day-calculation request; only valid after <see cref="Validate"/> passed.</summary>
    public LeaveDayRequest DayRequest => new(StartDate!.Value, EndDate!.Value, FirstDayIsHalfDay, LastDayIsHalfDay);

    /// <summary>Checks the values on their own; entitlement, reasons, overlaps and balances are checked against stored data.</summary>
    public IReadOnlyList<FieldError> Validate()
    {
        var errors = new List<FieldError>();
        if (LeaveTypeId is null)
        {
            errors.Add(new(nameof(LeaveTypeId), "Leave Type is required."));
        }

        if (StartDate is null)
        {
            errors.Add(new(nameof(StartDate), "Start Date is required."));
        }

        if (EndDate is null)
        {
            errors.Add(new(nameof(EndDate), "End Date is required."));
        }
        else if (StartDate is DateOnly start && EndDate < start)
        {
            errors.Add(new(nameof(EndDate), "End Date cannot be before Start Date."));
        }

        if (TrimmedManualDocumentNumber is { Length: > ManualDocumentNumberMaxLength })
        {
            errors.Add(new(nameof(ManualDocumentNumber), $"Manual Document Number cannot be longer than {ManualDocumentNumberMaxLength} characters."));
        }

        if (TrimmedNotes is { Length: > NotesMaxLength })
        {
            errors.Add(new(nameof(Notes), $"Notes cannot be longer than {NotesMaxLength} characters."));
        }

        return errors;
    }
}

/// <summary>
/// A leave document (dbo.Leave_Request) with its calculated days. Its Id is the system document number. While it is a
/// draft it can be edited and recalculated freely; it never touches balances. ModifiedDate is the concurrency token.
/// </summary>
public sealed class LeaveRequest
{
    private readonly List<LeaveRequestDay> days = [];

    private LeaveRequest()
    {
    }

    public int Id { get; private set; }

    public int EmployeeId { get; private set; }

    public int LeaveTypeId { get; private set; }

    public LeaveRequestSource Source { get; private set; }

    /// <summary>
    /// The bulk upload batch this request was submitted in (dbo.Leave_UploadBatch, script 17). Such a request has no
    /// approval run of its own: it is approved, declined or cancelled with its batch, never on its own.
    /// </summary>
    public int? UploadBatchId { get; private set; }

    public LeaveRequestStatus Status { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public bool FirstDayIsHalfDay { get; private set; }

    public bool LastDayIsHalfDay { get; private set; }

    public int? LeaveReasonId { get; private set; }

    /// <summary>Snapshot of the reason's description when it was chosen.</summary>
    public string? LeaveReasonDescription { get; private set; }

    public string? ManualDocumentNumber { get; private set; }

    public string? Notes { get; private set; }

    public LeaveBaseType LeaveBaseType { get; private set; }

    public bool IncludePublicHolidays { get; private set; }

    public BalanceUnit BalanceUnit { get; private set; }

    public decimal TotalUnits { get; private set; }

    public string? ScheduleFingerprint { get; private set; }

    public DateTime CalculatedDate { get; private set; }

    public int? SubmittedBy { get; private set; }

    public DateTime? SubmittedDate { get; private set; }

    public int? DecisionBy { get; private set; }

    public DateTime? DecisionDate { get; private set; }

    public string? DecisionReason { get; private set; }

    public int? CancelledBy { get; private set; }

    public DateTime? CancelledDate { get; private set; }

    public string? CancellationReason { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    public IReadOnlyList<LeaveRequestDay> Days => days;

    public long Version => AuditStamp.Version(CreatedDate, ModifiedDate);

    public bool IsDraft => Status == LeaveRequestStatus.Draft;

    public LeaveRequestDetails Details =>
        new(LeaveTypeId, StartDate, EndDate, FirstDayIsHalfDay, LastDayIsHalfDay, LeaveReasonId, ManualDocumentNumber, Notes);

    /// <summary>A new draft from validated details and a successful calculation for the same dates.</summary>
    public static LeaveRequest CreateDraft(
        int employeeId,
        LeaveRequestSource source,
        LeaveRequestDetails details,
        LeaveReasonChoice? reason,
        LeaveDayCalculation calculation,
        int userId,
        DateTime now)
    {
        var request = new LeaveRequest
        {
            EmployeeId = employeeId,
            Source = source,
            Status = LeaveRequestStatus.Draft,
            CreatedBy = userId,
            CreatedDate = now,
        };
        request.Apply(details, reason, calculation, now);
        return request;
    }

    /// <summary>A copy of this draft with new values and days; the caller saves it over the version it read.</summary>
    public LeaveRequest WithDraftChanges(LeaveRequestDetails details, LeaveReasonChoice? reason, LeaveDayCalculation calculation, int userId, DateTime now)
    {
        if (!IsDraft)
        {
            throw new InvalidOperationException("Only a draft can be edited.");
        }

        var copy = Copy(userId, now);
        copy.Apply(details, reason, calculation, now);
        return copy;
    }

    /// <summary>
    /// A copy of this submitted request with new values and days, before its first approval: it stays Submitted and the
    /// caller resubmits it (the approval run starts a new round) in the same transaction.
    /// </summary>
    public LeaveRequest WithPendingChanges(LeaveRequestDetails details, LeaveReasonChoice? reason, LeaveDayCalculation calculation, int userId, DateTime now)
    {
        RequireSubmitted();
        var copy = Copy(userId, now);
        copy.Apply(details, reason, calculation, now);
        return copy;
    }

    /// <summary>
    /// The cancelled copy of this approved request (only by the final approver or the Leave Master Approver; the caller
    /// reverses its ledger entries in the same transaction). Its dates stop counting as leave.
    /// </summary>
    public LeaveRequest CancelledAfterApproval(string reason, int userId, DateTime now)
    {
        if (Status != LeaveRequestStatus.Approved)
        {
            throw new InvalidOperationException("Only an approved request can be cancelled after approval.");
        }

        var copy = CopyWithDays(userId, now, active: false);
        copy.Status = LeaveRequestStatus.Cancelled;
        copy.CancelledBy = userId;
        copy.CancelledDate = copy.ModifiedDate;
        copy.CancellationReason = reason.Trim();
        return copy;
    }

    /// <summary>A cancelled copy of this draft. Its dates stop counting as leave (days become inactive).</summary>
    public LeaveRequest Cancelled(string reason, int userId, DateTime now)
    {
        if (!IsDraft)
        {
            throw new InvalidOperationException("Only a draft can be cancelled here; submitted and approved leave follow the approval workflow.");
        }

        var copy = Copy(userId, now);
        copy.Status = LeaveRequestStatus.Cancelled;
        copy.CancelledBy = userId;
        copy.CancelledDate = copy.ModifiedDate;
        copy.CancellationReason = reason.Trim();
        copy.days.AddRange(days.Select(day => day.Deactivated()));
        return copy;
    }

    /// <summary>A submitted copy of this draft (the approval engine routes it in the same transaction).</summary>
    public LeaveRequest Submitted(int userId, DateTime now)
    {
        if (!IsDraft)
        {
            throw new InvalidOperationException("Only a draft can be submitted.");
        }

        var copy = CopyWithDays(userId, now, active: true);
        copy.Status = LeaveRequestStatus.Submitted;
        copy.SubmittedBy = userId;
        copy.SubmittedDate = copy.ModifiedDate;
        return copy;
    }

    /// <summary>A submitted copy of this bulk-uploaded draft, as part of batch <paramref name="uploadBatchId"/>.</summary>
    public LeaveRequest SubmittedInBatch(int uploadBatchId, int userId, DateTime now)
    {
        if (Source != LeaveRequestSource.BulkUpload)
        {
            throw new InvalidOperationException("Only a bulk-uploaded request can be part of a batch.");
        }

        var copy = Submitted(userId, now);
        copy.UploadBatchId = uploadBatchId;
        return copy;
    }

    /// <summary>
    /// The approved copy of this submitted request, when its approval run finished. <paramref name="decisionBy"/> is the
    /// approver whose action completed it, or null when it was approved automatically.
    /// </summary>
    public LeaveRequest ApprovedByWorkflow(int? decisionBy, int userId, DateTime now)
    {
        RequireSubmitted();
        var copy = CopyWithDays(userId, now, active: true);
        copy.Status = LeaveRequestStatus.Approved;
        copy.DecisionBy = decisionBy;
        copy.DecisionDate = copy.ModifiedDate;
        return copy;
    }

    /// <summary>The declined copy of this submitted request; its dates stop counting as leave.</summary>
    public LeaveRequest DeclinedByWorkflow(string reason, int userId, DateTime now)
    {
        RequireSubmitted();
        var copy = CopyWithDays(userId, now, active: false);
        copy.Status = LeaveRequestStatus.Declined;
        copy.DecisionBy = userId;
        copy.DecisionDate = copy.ModifiedDate;
        copy.DecisionReason = reason.Trim();
        return copy;
    }

    /// <summary>The cancelled copy of this submitted (pending) request; its dates stop counting as leave.</summary>
    public LeaveRequest CancelledWhilePending(string reason, int userId, DateTime now)
    {
        RequireSubmitted();
        var copy = CopyWithDays(userId, now, active: false);
        copy.Status = LeaveRequestStatus.Cancelled;
        copy.CancelledBy = userId;
        copy.CancelledDate = copy.ModifiedDate;
        copy.CancellationReason = reason.Trim();
        return copy;
    }

    private void RequireSubmitted()
    {
        if (Status != LeaveRequestStatus.Submitted)
        {
            throw new InvalidOperationException("Only a submitted request can be decided by its approval workflow.");
        }
    }

    private LeaveRequest CopyWithDays(int userId, DateTime now, bool active)
    {
        var copy = Copy(userId, now);
        copy.days.AddRange(days.Select(day => active ? day.Copied() : day.Deactivated()));
        return copy;
    }

    private void Apply(LeaveRequestDetails details, LeaveReasonChoice? reason, LeaveDayCalculation calculation, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(calculation);
        if (!calculation.Succeeded || details.LeaveTypeId is null || details.StartDate is null || details.EndDate is null)
        {
            throw new ArgumentException("Validate the details and calculate the days first.", nameof(details));
        }

        if (reason is not null && reason.Id != details.LeaveReasonId)
        {
            throw new ArgumentException("The reason does not match the selected reason.", nameof(reason));
        }

        LeaveTypeId = details.LeaveTypeId.Value;
        StartDate = details.StartDate.Value;
        EndDate = details.EndDate.Value;
        FirstDayIsHalfDay = details.FirstDayIsHalfDay;
        LastDayIsHalfDay = details.LastDayIsHalfDay;
        LeaveReasonId = reason?.Id;
        LeaveReasonDescription = reason?.Description;
        ManualDocumentNumber = details.TrimmedManualDocumentNumber;
        Notes = details.TrimmedNotes;
        LeaveBaseType = calculation.Rules.BaseType;
        IncludePublicHolidays = calculation.Rules.IncludePublicHolidays;
        BalanceUnit = calculation.Rules.Unit;
        TotalUnits = calculation.TotalUnits;
        ScheduleFingerprint = calculation.ScheduleFingerprint;
        CalculatedDate = now;
        days.Clear();
        days.AddRange(calculation.Days.Select(day => LeaveRequestDay.From(day, Id, EmployeeId)));
    }

    private LeaveRequest Copy(int userId, DateTime now) => new()
    {
        Id = Id,
        EmployeeId = EmployeeId,
        LeaveTypeId = LeaveTypeId,
        Source = Source,
        UploadBatchId = UploadBatchId,
        Status = Status,
        StartDate = StartDate,
        EndDate = EndDate,
        FirstDayIsHalfDay = FirstDayIsHalfDay,
        LastDayIsHalfDay = LastDayIsHalfDay,
        LeaveReasonId = LeaveReasonId,
        LeaveReasonDescription = LeaveReasonDescription,
        ManualDocumentNumber = ManualDocumentNumber,
        Notes = Notes,
        LeaveBaseType = LeaveBaseType,
        IncludePublicHolidays = IncludePublicHolidays,
        BalanceUnit = BalanceUnit,
        TotalUnits = TotalUnits,
        ScheduleFingerprint = ScheduleFingerprint,
        CalculatedDate = CalculatedDate,
        SubmittedBy = SubmittedBy,
        SubmittedDate = SubmittedDate,
        DecisionBy = DecisionBy,
        DecisionDate = DecisionDate,
        DecisionReason = DecisionReason,
        CancelledBy = CancelledBy,
        CancelledDate = CancelledDate,
        CancellationReason = CancellationReason,
        CreatedBy = CreatedBy,
        CreatedDate = CreatedDate,
        ModifiedBy = userId,
        ModifiedDate = AuditStamp.Next(now, ModifiedDate ?? CreatedDate),
    };
}

/// <summary>The Reason for Leave chosen on a request: its Id and the description to snapshot.</summary>
public sealed record LeaveReasonChoice(int Id, string Description);

/// <summary>One calculated date of a request (dbo.Leave_RequestDay), stored so the charge stays explainable.</summary>
public sealed class LeaveRequestDay
{
    private LeaveRequestDay()
    {
    }

    public int LeaveRequestId { get; private set; }

    public DateOnly LeaveDate { get; private set; }

    public int EmployeeId { get; private set; }

    /// <summary>False once the request is declined or cancelled: the date is free for other leave.</summary>
    public bool IsActive { get; private set; }

    public int? ShiftRotationId { get; private set; }

    public int? RotationWeekId { get; private set; }

    public int? WeekNo { get; private set; }

    public int? ShiftId { get; private set; }

    public string? ShiftName { get; private set; }

    public decimal? ScheduledHours { get; private set; }

    public int? PublicHolidayId { get; private set; }

    public string? PublicHolidayName { get; private set; }

    public decimal Portion { get; private set; }

    public decimal ChargedUnits { get; private set; }

    public DayExclusion Exclusion { get; private set; }

    internal static LeaveRequestDay From(LeaveDayCharge day, int leaveRequestId, int employeeId)
    {
        var holiday = day.PublicHoliday?.Sources[0];
        return new LeaveRequestDay
        {
            LeaveRequestId = leaveRequestId,
            LeaveDate = day.Date,
            EmployeeId = employeeId,
            IsActive = true,
            ShiftRotationId = day.Schedule?.RotationId,
            RotationWeekId = day.Schedule?.RotationWeekId,
            WeekNo = day.Schedule?.WeekNo,
            ShiftId = day.Schedule?.ShiftId,
            ShiftName = day.Schedule?.ShiftName,
            ScheduledHours = day.Schedule?.ScheduledHours,
            PublicHolidayId = holiday?.HolidayId,
            PublicHolidayName = holiday?.Description,
            Portion = day.Portion,
            ChargedUnits = day.ChargedUnits,
            Exclusion = day.Exclusion,
        };
    }

    internal LeaveRequestDay Copied() => (LeaveRequestDay)MemberwiseClone();

    internal LeaveRequestDay Deactivated()
    {
        var copy = (LeaveRequestDay)MemberwiseClone();
        copy.IsActive = false;
        return copy;
    }
}

/// <summary>A snapshot of a request after one change (dbo.Leave_RequestHistory, insert-only).</summary>
public sealed class LeaveRequestHistory
{
    private LeaveRequestHistory()
    {
    }

    public long Id { get; private set; }

    public int LeaveRequestId { get; private set; }

    public int EmployeeId { get; private set; }

    public LeaveRequestChangeType ChangeType { get; private set; }

    public LeaveRequestStatus Status { get; private set; }

    public int LeaveTypeId { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public bool FirstDayIsHalfDay { get; private set; }

    public bool LastDayIsHalfDay { get; private set; }

    public int? LeaveReasonId { get; private set; }

    public string? ManualDocumentNumber { get; private set; }

    public decimal TotalUnits { get; private set; }

    public string? Comment { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static LeaveRequestHistory Capture(LeaveRequest request, LeaveRequestChangeType changeType, string? comment, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new LeaveRequestHistory
        {
            LeaveRequestId = request.Id,
            EmployeeId = request.EmployeeId,
            ChangeType = changeType,
            Status = request.Status,
            LeaveTypeId = request.LeaveTypeId,
            StartDate = request.StartDate,
            EndDate = request.EndDate,
            FirstDayIsHalfDay = request.FirstDayIsHalfDay,
            LastDayIsHalfDay = request.LastDayIsHalfDay,
            LeaveReasonId = request.LeaveReasonId,
            ManualDocumentNumber = request.ManualDocumentNumber,
            TotalUnits = request.TotalUnits,
            Comment = comment,
            ChangedBy = userId,
            ChangedDate = now,
        };
    }
}
