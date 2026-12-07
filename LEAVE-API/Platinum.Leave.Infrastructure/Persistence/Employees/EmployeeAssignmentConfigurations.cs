using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Infrastructure.Persistence.Configurations;

namespace Platinum.Leave.Infrastructure.Persistence.Employees;

// Map the dbo.Leave_Employee* tables created manually in EMS (no EF migrations).

/// <summary>dbo.Leave_EmployeeAssignment.</summary>
internal sealed class EmployeeLeaveAssignmentConfiguration : IEntityTypeConfiguration<EmployeeLeaveAssignment>
{
    public void Configure(EntityTypeBuilder<EmployeeLeaveAssignment> builder)
    {
        builder.ToTable("Leave_EmployeeAssignment", "dbo");
        builder.HasKey(assignment => assignment.Id);
        builder.Property(assignment => assignment.Id).ValueGeneratedOnAdd();
        builder.Ignore(assignment => assignment.Version);

        builder.HasOne<EmployeeRow>().WithMany().HasForeignKey(assignment => assignment.EmployeeId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<LeaveScheme>().WithMany().HasForeignKey(assignment => assignment.LeaveSchemeId).OnDelete(DeleteBehavior.NoAction);

        builder.Property(assignment => assignment.AssignmentType).HasConversion<byte>();
        builder.Property(assignment => assignment.Status).HasConversion<byte>();
        builder.Property(assignment => assignment.Reason).HasMaxLength(500);
        builder.Property(assignment => assignment.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(assignment => assignment.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

/// <summary>dbo.Leave_EmployeeLeaveType (additional Leave Types).</summary>
internal sealed class EmployeeExtraLeaveTypeConfiguration : IEntityTypeConfiguration<EmployeeExtraLeaveType>
{
    public void Configure(EntityTypeBuilder<EmployeeExtraLeaveType> builder)
    {
        builder.ToTable("Leave_EmployeeLeaveType", "dbo");
        builder.HasKey(extra => extra.Id);
        builder.Property(extra => extra.Id).ValueGeneratedOnAdd();
        builder.Ignore(extra => extra.Version);

        builder.HasOne<EmployeeRow>().WithMany().HasForeignKey(extra => extra.EmployeeId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<LeaveType>().WithMany().HasForeignKey(extra => extra.LeaveTypeId).OnDelete(DeleteBehavior.NoAction);

        builder.Property(extra => extra.Status).HasConversion<byte>();
        builder.Property(extra => extra.Reason).HasMaxLength(500).IsRequired();
        builder.Property(extra => extra.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(extra => extra.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

/// <summary>dbo.Leave_EmployeeLeaveTypeHistory (insert-only snapshots; no FK to the row).</summary>
internal sealed class EmployeeExtraLeaveTypeHistoryConfiguration : IEntityTypeConfiguration<EmployeeExtraLeaveTypeHistory>
{
    public void Configure(EntityTypeBuilder<EmployeeExtraLeaveTypeHistory> builder)
    {
        builder.ToTable("Leave_EmployeeLeaveTypeHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();

        builder.Property(history => history.ChangeType).HasConversion<byte>();
        builder.Property(history => history.Status).HasConversion<byte>();
        builder.Property(history => history.Reason).HasMaxLength(500).IsRequired();
        builder.Property(history => history.ChangeReason).HasMaxLength(500);
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

/// <summary>dbo.Leave_EmployeeAssignmentHistory (insert-only snapshots; no FK to the assignment row).</summary>
internal sealed class EmployeeLeaveAssignmentHistoryConfiguration : IEntityTypeConfiguration<EmployeeLeaveAssignmentHistory>
{
    public void Configure(EntityTypeBuilder<EmployeeLeaveAssignmentHistory> builder)
    {
        builder.ToTable("Leave_EmployeeAssignmentHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();

        builder.Property(history => history.ChangeType).HasConversion<byte>();
        builder.Property(history => history.AssignmentType).HasConversion<byte>();
        builder.Property(history => history.Status).HasConversion<byte>();
        builder.Property(history => history.Reason).HasMaxLength(500);
        builder.Property(history => history.ChangeReason).HasMaxLength(500);
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}
