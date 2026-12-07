using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Domain.Configuration;

namespace Platinum.Leave.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps the existing dbo.Payroll_LeaveSetup table. Provider-neutral: CLR store types are chosen so
/// SQL Server reads tinyint/smallint natively and PostgreSQL maps them to smallint.
/// </summary>
internal sealed class LeaveSetupConfiguration : IEntityTypeConfiguration<LeaveSetup>
{
    public void Configure(EntityTypeBuilder<LeaveSetup> builder)
    {
        builder.ToTable("Payroll_LeaveSetup", "dbo");
        builder.HasKey(setup => setup.Id);
        builder.Property(setup => setup.Id).ValueGeneratedOnAdd();

        builder.Ignore(setup => setup.Settings);

        builder.Property(setup => setup.PriorFinancialYearProcessingMonths).HasConversion<byte>();

        builder.Property(setup => setup.EscalationDurationDays).HasConversion<short>();
        // V3 "Approval Reminder After (Days)" is stored in the existing ApprovalReminderIntervalDays column.
        builder.Property(setup => setup.ApprovalReminderAfterDays)
            .HasColumnName("ApprovalReminderIntervalDays")
            .HasConversion<short?>();
        builder.Property(setup => setup.ApprovalReminderRepeatDays).HasConversion<short?>(); // script 26
        builder.Property(setup => setup.NotificationForfeitLeaveDays).HasConversion<short?>();

        // CreatedBy/ModifiedBy are int columns holding User_UserDetail.User_ID (mapped by convention).
        builder.Property(setup => setup.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(setup => setup.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}
