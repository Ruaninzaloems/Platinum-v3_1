using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Application.Notifications;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.BulkUploads;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.Notifications;
using Platinum.Leave.Infrastructure.Persistence.Configurations;
using Platinum.Leave.Infrastructure.Persistence.Employees;
using Platinum.Leave.Infrastructure.Persistence.Users;

namespace Platinum.Leave.Infrastructure.Persistence.Notifications;

// Map the tables of docs/database/26-leave-notifications.sql (no EF migrations).

/// <summary>dbo.Leave_Notification: the outbox and its delivery log.</summary>
internal sealed class LeaveNotificationConfiguration : IEntityTypeConfiguration<LeaveNotification>
{
    public void Configure(EntityTypeBuilder<LeaveNotification> builder)
    {
        builder.ToTable("Leave_Notification", "dbo");
        builder.HasKey(notification => notification.Id);
        builder.Property(notification => notification.Id).ValueGeneratedOnAdd();
        builder.Property(notification => notification.DedupeKey).HasMaxLength(LeaveNotification.DedupeKeyMaxLength).IsRequired();
        builder.Property(notification => notification.Kind).HasConversion<byte>();
        builder.Property(notification => notification.Channel).HasConversion<byte>();
        builder.Property(notification => notification.RecipientRole).HasConversion<byte>();
        builder.Property(notification => notification.RecipientName).HasMaxLength(LeaveNotification.NameMaxLength);
        builder.Property(notification => notification.Address).HasMaxLength(LeaveNotification.AddressMaxLength);
        builder.Property(notification => notification.Subject).HasMaxLength(LeaveNotification.SubjectMaxLength).IsRequired();
        builder.Property(notification => notification.Body).IsRequired();
        builder.Property(notification => notification.TransactionType).HasConversion<byte>();
        builder.Property(notification => notification.DocumentNumber).HasMaxLength(LeaveNotification.DocumentNumberMaxLength).IsRequired();
        builder.Property(notification => notification.Status).HasConversion<byte>();
        builder.Property(notification => notification.SkipReason).HasMaxLength(LeaveNotification.SkipReasonMaxLength);
        builder.Property(notification => notification.LastError).HasMaxLength(LeaveNotification.ErrorMaxLength);
        builder.Property(notification => notification.DeliveredTo).HasMaxLength(LeaveNotification.AddressMaxLength);
        builder.Property(notification => notification.NextAttemptDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(notification => notification.ClaimedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(notification => notification.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(notification => notification.SentDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

/// <summary>dbo.Leave_NotificationCursor: the single row (Id 1) with the last approval event already notified.</summary>
internal sealed class NotificationCursorRow
{
    public const byte SingleId = 1;

    public byte Id { get; set; }

    public long LastApprovalEventId { get; set; }

    public DateTime ModifiedDate { get; set; }
}

internal sealed class NotificationCursorRowConfiguration : IEntityTypeConfiguration<NotificationCursorRow>
{
    public void Configure(EntityTypeBuilder<NotificationCursorRow> builder)
    {
        builder.ToTable("Leave_NotificationCursor", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

internal sealed class NotificationStore(PlatinumLeaveDbContext dbContext) : INotificationStore
{
    public async Task<long?> GetCursorAsync(CancellationToken cancellationToken) =>
        await dbContext.Set<NotificationCursorRow>()
            .AsNoTracking()
            .Where(row => row.Id == NotificationCursorRow.SingleId)
            .Select(row => (long?)row.LastApprovalEventId)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<ApprovalEvent>> GetEventsAfterAsync(long afterId, int take, CancellationToken cancellationToken) =>
        await dbContext.Set<ApprovalEvent>()
            .AsNoTracking()
            .Where(approvalEvent => approvalEvent.Id > afterId)
            .OrderBy(approvalEvent => approvalEvent.Id)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlySet<string>> GetExistingKeysAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in keys.Distinct(StringComparer.OrdinalIgnoreCase).Chunk(500))
        {
            found.UnionWith(await dbContext.Set<LeaveNotification>()
                .AsNoTracking()
                .Where(notification => chunk.Contains(notification.DedupeKey))
                .Select(notification => notification.DedupeKey)
                .ToListAsync(cancellationToken));
        }

        return found;
    }

    public void Add(LeaveNotification notification) => dbContext.Set<LeaveNotification>().Add(notification);

    public async Task SaveGeneratedAsync(long? newCursor, DateTime now, CancellationToken cancellationToken)
    {
        if (newCursor is long eventId)
        {
            var cursor = await dbContext.Set<NotificationCursorRow>().FirstAsync(row => row.Id == NotificationCursorRow.SingleId, cancellationToken);
            if (eventId > cursor.LastApprovalEventId)
            {
                cursor.LastApprovalEventId = eventId;
                cursor.ModifiedDate = now;
            }
        }

        // One SaveChanges: the notifications and the cursor commit together (a second worker that generated the same
        // rows fails on the unique DedupeKey and writes nothing).
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<long>> GetDueAsync(
        DateTime now,
        DateTime staleBefore,
        IReadOnlyCollection<NotificationChannel> channels,
        int take,
        CancellationToken cancellationToken) =>
        await Due(dbContext.Set<LeaveNotification>().AsNoTracking(), now, staleBefore)
            .Where(notification => channels.Contains(notification.Channel))
            .OrderBy(notification => notification.Id)
            .Select(notification => notification.Id)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<bool> TryClaimAsync(long id, DateTime now, DateTime staleBefore, CancellationToken cancellationToken)
    {
        var rows = await Due(dbContext.Set<LeaveNotification>(), now, staleBefore)
            .Where(notification => notification.Id == id)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(notification => notification.Status, NotificationStatus.Sending)
                    .SetProperty(notification => notification.ClaimedDate, now),
                cancellationToken);
        if (rows >= 0)
        {
            return rows == 1;
        }

        // The server reports no row count (SET NOCOUNT ON as a default): check that the claim is ours.
        var claimed = await dbContext.Set<LeaveNotification>()
            .AsNoTracking()
            .Where(notification => notification.Id == id && notification.Status == NotificationStatus.Sending)
            .Select(notification => notification.ClaimedDate)
            .FirstOrDefaultAsync(cancellationToken);
        return claimed is DateTime at && Math.Abs((at - now).TotalSeconds) < 1;
    }

    public Task<LeaveNotification?> GetAsync(long id, CancellationToken cancellationToken) =>
        dbContext.Set<LeaveNotification>().FirstOrDefaultAsync(notification => notification.Id == id, cancellationToken);

    public Task SaveAsync(CancellationToken cancellationToken) => dbContext.SaveChangesAsync(cancellationToken);

    private static IQueryable<LeaveNotification> Due(IQueryable<LeaveNotification> rows, DateTime now, DateTime staleBefore) =>
        rows.Where(notification =>
            (notification.Status == NotificationStatus.Pending && (notification.NextAttemptDate == null || notification.NextAttemptDate <= now))
            || (notification.Status == NotificationStatus.Sending && notification.ClaimedDate < staleBefore));
}

/// <summary>Employees (dbo.Payroll_Employee) and users (dbo.User_UserDetail) with their addresses; read-only.</summary>
internal sealed class NotificationDirectory(PlatinumLeaveDbContext dbContext) : INotificationDirectory
{
    public async Task<IReadOnlyDictionary<int, EmployeeContact>> GetEmployeesAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken)
    {
        var ids = employeeIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<int, EmployeeContact>();
        }

        var employees = await dbContext.Set<EmployeeRow>()
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.Id))
            .Select(employee => new { employee.Id, employee.FirstName, employee.SecondName, employee.Surname, employee.MethodOfCommunication, employee.EmailAddress, employee.CellNumber })
            .ToListAsync(cancellationToken);
        var logins = await dbContext.Set<UserDetail>()
            .AsNoTracking()
            .Where(user => user.EmployeeId != null && ids.Contains(user.EmployeeId.Value) && user.Enabled != false && user.Email != null)
            .OrderBy(user => user.UserId)
            .Select(user => new { EmployeeId = user.EmployeeId!.Value, user.Email })
            .ToListAsync(cancellationToken);
        var loginEmail = logins
            .Select(login => (login.EmployeeId, Email: NotificationAddresses.Email(login.Email)))
            .Where(login => login.Email is not null)
            .GroupBy(login => login.EmployeeId)
            .ToDictionary(group => group.Key, group => group.First().Email);

        return employees.ToDictionary(
            employee => employee.Id,
            employee => new EmployeeContact(
                employee.Id,
                string.Join(' ', new[] { employee.FirstName, employee.SecondName, employee.Surname }
                    .Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim())),
                employee.Id.ToString("D8", CultureInfo.InvariantCulture),
                (CommunicationMethods)(employee.MethodOfCommunication ?? 0),
                string.IsNullOrWhiteSpace(employee.EmailAddress) ? null : employee.EmailAddress.Trim(),
                string.IsNullOrWhiteSpace(employee.CellNumber) ? null : employee.CellNumber.Trim(),
                loginEmail.GetValueOrDefault(employee.Id)));
    }

    public async Task<IReadOnlyDictionary<int, UserContact>> GetUsersAsync(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Where(id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<int, UserContact>();
        }

        var users = await dbContext.Set<UserDetail>()
            .AsNoTracking()
            .Where(user => ids.Contains(user.UserId))
            .Select(user => new { user.UserId, user.FirstName, user.LastName, user.Email, user.EmployeeId, user.Enabled })
            .ToListAsync(cancellationToken);
        return users.ToDictionary(
            user => user.UserId,
            user => new UserContact(
                user.UserId,
                $"{user.FirstName?.Trim()} {user.LastName?.Trim()}".Trim(),
                user.Enabled == false ? null : NotificationAddresses.Email(user.Email),
                user.EmployeeId is > 0 ? user.EmployeeId : null));
    }
}

/// <summary>The request, adjustment or bulk upload a notification is about (read-only projections).</summary>
internal sealed class NotificationSubjectReader(PlatinumLeaveDbContext dbContext) : INotificationSubjectReader
{
    public async Task<NotificationSubject?> GetAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (subject.IsBatch)
        {
            var batch = await dbContext.Set<UploadBatch>()
                .AsNoTracking()
                .Where(row => row.Id == subject.Id)
                .Select(row => new { row.UploadType, row.FileName, row.LineCount, row.Comment, row.SubmittedBy })
                .FirstOrDefaultAsync(cancellationToken);
            return batch is null
                ? null
                : new NotificationSubject(subject, null, null, null, null, null, null, null, batch.Comment, CapturedOnBehalf: true, batch.SubmittedBy,
                    batch.UploadType, batch.LineCount, batch.FileName);
        }

        if (subject.IsRequest)
        {
            var request = await dbContext.Set<LeaveRequest>()
                .AsNoTracking()
                .Where(row => row.Id == subject.Id)
                .Select(row => new
                {
                    row.EmployeeId, row.LeaveTypeId, row.StartDate, row.EndDate, row.TotalUnits, row.BalanceUnit,
                    row.LeaveReasonDescription, row.Source, row.CreatedBy,
                })
                .FirstOrDefaultAsync(cancellationToken);
            return request is null
                ? null
                : new NotificationSubject(subject, request.EmployeeId, await LeaveTypeAsync(request.LeaveTypeId, cancellationToken),
                    request.StartDate, request.EndDate, request.TotalUnits, request.BalanceUnit, null, request.LeaveReasonDescription,
                    request.Source != LeaveRequestSource.SelfService, request.CreatedBy);
        }

        var adjustment = await dbContext.Set<LeaveAdjustment>()
            .AsNoTracking()
            .Where(row => row.Id == subject.Id)
            .Select(row => new { row.EmployeeId, row.LeaveTypeId, row.EffectiveDate, row.Units, row.BalanceUnit, row.AdjustmentType, row.Reason, row.CreatedBy })
            .FirstOrDefaultAsync(cancellationToken);
        return adjustment is null
            ? null
            : new NotificationSubject(subject, adjustment.EmployeeId, await LeaveTypeAsync(adjustment.LeaveTypeId, cancellationToken),
                adjustment.EffectiveDate, null, adjustment.Units, adjustment.BalanceUnit, adjustment.AdjustmentType, adjustment.Reason,
                CapturedOnBehalf: true, adjustment.CreatedBy);
    }

    private async Task<string?> LeaveTypeAsync(int leaveTypeId, CancellationToken cancellationToken) =>
        (await dbContext.Set<LeaveType>()
            .AsNoTracking()
            .Where(type => type.Id == leaveTypeId)
            .Select(type => type.Description)
            .FirstOrDefaultAsync(cancellationToken))?.Trim();
}
