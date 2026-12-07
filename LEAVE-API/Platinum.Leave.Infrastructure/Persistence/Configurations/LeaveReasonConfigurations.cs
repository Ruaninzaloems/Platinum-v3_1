using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Domain.Configuration.LeaveReasons;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Infrastructure.Persistence.Configurations;

// Map the dbo.Leave_Reason* tables created manually in EMS (no EF migrations).

/// <summary>
/// dbo.Leave_Reason. Concurrency is applied by the repository's conditional UPDATE on ModifiedDate, not by EF tokens.
/// UX_Leave_Reason_LeaveType_Description (case-insensitive collation) blocks duplicate descriptions per Leave Type.
/// </summary>
internal sealed class LeaveReasonConfiguration : IEntityTypeConfiguration<LeaveReason>
{
    public void Configure(EntityTypeBuilder<LeaveReason> builder)
    {
        builder.ToTable("Leave_Reason", "dbo");
        builder.HasKey(reason => reason.Id);
        builder.Property(reason => reason.Id).ValueGeneratedOnAdd();

        builder.Ignore(reason => reason.Version);
        builder.Ignore(reason => reason.Details);

        builder.HasOne<LeaveType>().WithMany().HasForeignKey(reason => reason.LeaveTypeId).OnDelete(DeleteBehavior.NoAction);

        builder.Property(reason => reason.Description).HasMaxLength(LeaveReasonDetails.DescriptionMaxLength).IsRequired();
        builder.Property(reason => reason.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(reason => reason.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

/// <summary>dbo.Leave_ReasonHistory (insert-only snapshots).</summary>
internal sealed class LeaveReasonHistoryConfiguration : IEntityTypeConfiguration<LeaveReasonHistory>
{
    public void Configure(EntityTypeBuilder<LeaveReasonHistory> builder)
    {
        builder.ToTable("Leave_ReasonHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();

        builder.HasOne<LeaveReason>().WithMany().HasForeignKey(history => history.LeaveReasonId).OnDelete(DeleteBehavior.NoAction);

        builder.Property(history => history.ChangeType).HasConversion<byte>();
        builder.Property(history => history.Description).HasMaxLength(LeaveReasonDetails.DescriptionMaxLength).IsRequired();
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}
