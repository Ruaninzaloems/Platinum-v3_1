using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Infrastructure.Persistence.Configurations;

namespace Platinum.Leave.Infrastructure.Persistence.LeaveRequests;

// Map the tables of docs/database/05-leave-requests-and-ledger.sql (created manually; no EF migrations).

/// <summary>
/// dbo.Leave_Request. Concurrency is applied by the repository's conditional UPDATE on ModifiedDate. The database also
/// ties every day to the request's employee (composite FK); EF only needs the request Id.
/// </summary>
internal sealed class LeaveRequestConfiguration : IEntityTypeConfiguration<LeaveRequest>
{
    public void Configure(EntityTypeBuilder<LeaveRequest> builder)
    {
        builder.ToTable("Leave_Request", "dbo");
        builder.HasKey(request => request.Id);
        builder.Property(request => request.Id).ValueGeneratedOnAdd();

        builder.Ignore(request => request.Version);
        builder.Ignore(request => request.IsDraft);
        builder.Ignore(request => request.Details);

        builder.Property(request => request.Source).HasConversion<byte>();
        builder.Property(request => request.Status).HasConversion<byte>();
        builder.Property(request => request.LeaveBaseType).HasConversion<byte>();
        builder.Property(request => request.BalanceUnit).HasConversion<byte>();

        builder.Property(request => request.LeaveReasonDescription).HasMaxLength(200);
        builder.Property(request => request.ManualDocumentNumber).HasMaxLength(LeaveRequestDetails.ManualDocumentNumberMaxLength);
        builder.Property(request => request.Notes).HasMaxLength(LeaveRequestDetails.NotesMaxLength);
        builder.Property(request => request.DecisionReason).HasMaxLength(500);
        builder.Property(request => request.CancellationReason).HasMaxLength(500);
        builder.Property(request => request.ScheduleFingerprint).HasMaxLength(64).IsFixedLength().IsUnicode(false);
        builder.Property(request => request.TotalUnits).HasPrecision(18, 4);

        builder.Property(request => request.CalculatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(request => request.SubmittedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(request => request.DecisionDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(request => request.CancelledDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
        builder.Property(request => request.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(request => request.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);

        builder.HasMany(request => request.Days).WithOne().HasForeignKey(day => day.LeaveRequestId).OnDelete(DeleteBehavior.NoAction);
        builder.Navigation(request => request.Days).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class LeaveRequestDayConfiguration : IEntityTypeConfiguration<LeaveRequestDay>
{
    public void Configure(EntityTypeBuilder<LeaveRequestDay> builder)
    {
        builder.ToTable("Leave_RequestDay", "dbo");
        builder.HasKey(day => new { day.LeaveRequestId, day.LeaveDate });
        builder.Property(day => day.LeaveRequestId).ValueGeneratedNever();
        builder.Property(day => day.ShiftName).HasMaxLength(200);
        builder.Property(day => day.ScheduledHours).HasPrecision(19, 2);
        builder.Property(day => day.PublicHolidayName).HasMaxLength(200);
        builder.Property(day => day.Portion).HasPrecision(3, 2);
        builder.Property(day => day.ChargedUnits).HasPrecision(18, 4);
        builder.Property(day => day.Exclusion).HasConversion<byte>();
    }
}

/// <summary>dbo.Leave_RequestHistory (insert-only snapshots).</summary>
internal sealed class LeaveRequestHistoryConfiguration : IEntityTypeConfiguration<LeaveRequestHistory>
{
    public void Configure(EntityTypeBuilder<LeaveRequestHistory> builder)
    {
        builder.ToTable("Leave_RequestHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();
        builder.Property(history => history.ChangeType).HasConversion<byte>();
        builder.Property(history => history.Status).HasConversion<byte>();
        builder.Property(history => history.ManualDocumentNumber).HasMaxLength(LeaveRequestDetails.ManualDocumentNumberMaxLength);
        builder.Property(history => history.TotalUnits).HasPrecision(18, 4);
        builder.Property(history => history.Comment).HasMaxLength(500);
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

/// <summary>dbo.Leave_RequestDayAllocation: the pending reservation of a submitted request per date and deduction priority rule.</summary>
internal sealed class LeaveRequestDayAllocationRow
{
    public int LeaveRequestId { get; set; }

    public DateOnly LeaveDate { get; set; }

    public int LeaveTypeRuleId { get; set; }

    public decimal Units { get; set; }

    public bool IsNegative { get; set; }
}

internal sealed class LeaveRequestDayAllocationRowConfiguration : IEntityTypeConfiguration<LeaveRequestDayAllocationRow>
{
    public void Configure(EntityTypeBuilder<LeaveRequestDayAllocationRow> builder)
    {
        builder.ToTable("Leave_RequestDayAllocation", "dbo");
        builder.HasKey(row => new { row.LeaveRequestId, row.LeaveDate, row.LeaveTypeRuleId, row.IsNegative });
        builder.Property(row => row.LeaveRequestId).ValueGeneratedNever();
        builder.Property(row => row.Units).HasPrecision(18, 4);
    }
}

/// <summary>dbo.Leave_Ledger: read here for balances. Posting (insert-only, append-only trigger) comes with approval and adjustments.</summary>
internal sealed class LedgerEntryRow
{
    public long Id { get; set; }

    public int EmployeeId { get; set; }

    public int LeaveTypeId { get; set; }

    public int LeaveTypeRuleId { get; set; }

    public byte EntryType { get; set; }

    public DateOnly EffectiveDate { get; set; }

    public decimal Units { get; set; }

    public byte BucketKind { get; set; }

    public DateOnly? CycleStartDate { get; set; }

    public DateOnly? ExpiryDate { get; set; }

    public byte SourceKind { get; set; }

    public int? SourceId { get; set; }

    public DateOnly? SourceDate { get; set; }

    public long? ReversesEntryId { get; set; }

    public int PostedBy { get; set; }

    public DateTime PostedAt { get; set; }
}

/// <summary>Leave_Ledger.EntryType codes (see the table script).</summary>
internal static class LedgerEntryTypes
{
    public const byte Opening = 1;
    public const byte Accrual = 2;
    public const byte Taken = 3;
    public const byte Adjustment = 4;
    public const byte CarryForward = 5;
    public const byte Forfeit = 6;
    public const byte Encashed = 7;
}

internal sealed class LedgerEntryRowConfiguration : IEntityTypeConfiguration<LedgerEntryRow>
{
    public void Configure(EntityTypeBuilder<LedgerEntryRow> builder)
    {
        builder.ToTable("Leave_Ledger", "dbo", table => table.HasTrigger("TR_Leave_Ledger_AppendOnly"));
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedOnAdd();
        builder.Property(row => row.Units).HasPrecision(18, 4);
        builder.Property(row => row.PostedAt).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}
