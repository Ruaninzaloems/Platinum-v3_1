using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Infrastructure.Persistence.Configurations;

// Map the dbo.Leave_Type* tables created manually in EMS (no EF migrations). Codes are tinyint and counts smallint, so
// int properties are converted to byte/short; PostgreSQL maps both to smallint.

/// <summary>dbo.Leave_Type. ModifiedDate is the optimistic-concurrency token.</summary>
internal sealed class LeaveTypeConfiguration : IEntityTypeConfiguration<LeaveType>
{
    public void Configure(EntityTypeBuilder<LeaveType> builder)
    {
        builder.ToTable("Leave_Type", "dbo");
        builder.HasKey(type => type.Id);
        builder.Property(type => type.Id).ValueGeneratedOnAdd();

        builder.Ignore(type => type.Details);
        builder.Ignore(type => type.Version);
        builder.Ignore(type => type.NextDeductionPriority);

        builder.Property(type => type.Description).HasMaxLength(ValueRules.DescriptionMaxLength).IsRequired();
        builder.Property(type => type.LeaveBaseType).HasConversion<byte>();
        builder.Property(type => type.BalanceUnit).HasConversion<byte>();
        builder.Property(type => type.CycleStartBasis).HasConversion<byte>();
        builder.Property(type => type.CycleLengthMonths).HasConversion<short>();
        builder.Property(type => type.MaxAccumulation).HasPrecision(9, 2);
        builder.Property(type => type.DocumentRequiredAfterDays).HasPrecision(9, 2);
        builder.Property(type => type.DocumentRequiredAfterOccurrences).HasConversion<short?>();
        builder.Property(type => type.DocumentOccurrencePeriodWeeks).HasConversion<short?>();
        builder.Property(type => type.NegativeBalanceLimit).HasPrecision(9, 2);
        builder.Property(type => type.MinEncashment).HasPrecision(9, 2);
        builder.Property(type => type.MaxEncashment).HasPrecision(9, 2);

        builder.Property(type => type.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(type => type.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional).IsConcurrencyToken();

        // The database FK is NO ACTION; ClientCascade only lets a rule removed from the collection be deleted.
        builder.HasMany(type => type.Rules)
            .WithOne()
            .HasForeignKey(rule => rule.LeaveTypeId)
            .OnDelete(DeleteBehavior.ClientCascade);
        builder.Navigation(type => type.Rules).HasField("rules").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>dbo.Leave_TypeRule. ModifiedDate is the optimistic-concurrency token.</summary>
internal sealed class LeaveTypeRuleConfiguration : IEntityTypeConfiguration<LeaveTypeRule>
{
    public void Configure(EntityTypeBuilder<LeaveTypeRule> builder)
    {
        builder.ToTable("Leave_TypeRule", "dbo");
        builder.HasKey(rule => rule.Id);
        builder.Property(rule => rule.Id).ValueGeneratedOnAdd();

        builder.Ignore(rule => rule.Details);
        builder.Ignore(rule => rule.Version);
        builder.Ignore(rule => rule.IsOpenEnded);

        builder.Property(rule => rule.DeductionPriority).HasConversion<byte>();
        builder.Property(rule => rule.Description).HasMaxLength(ValueRules.DescriptionMaxLength).IsRequired();
        builder.Property(rule => rule.ServiceFrom).HasConversion<short>();
        builder.Property(rule => rule.ServiceTo).HasConversion<short?>();
        builder.Property(rule => rule.ServiceUnit).HasConversion<byte>();
        builder.Property(rule => rule.AccrualInterval).HasConversion<byte>();
        builder.Property(rule => rule.AccrualAmount).HasPrecision(9, 4);
        builder.Property(rule => rule.AccrualPerUnitsWorked).HasPrecision(9, 2);
        builder.Property(rule => rule.MaxAccumulation).HasPrecision(9, 2);
        builder.Property(rule => rule.MaxCarryForward).HasPrecision(9, 2);
        builder.Property(rule => rule.CarryForwardExpiryDays).HasConversion<short?>();
        builder.Property(rule => rule.CarryForwardBalanceThreshold).HasPrecision(9, 2);
        builder.Property(rule => rule.PaymentType).HasConversion<byte>();

        builder.Property(rule => rule.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(rule => rule.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional).IsConcurrencyToken();

        builder.Ignore(rule => rule.SalaryHeadIds);

        // dbo.Leave_TypeRuleSalaryHead (docs/database/18-leave-accruals.sql): loaded and saved with the rule.
        builder.OwnsMany(rule => rule.SalaryHeads, head =>
        {
            head.ToTable("Leave_TypeRuleSalaryHead", "dbo");
            head.WithOwner().HasForeignKey("LeaveTypeRuleId");
            head.HasKey("LeaveTypeRuleId", nameof(LeaveTypeRuleSalaryHead.SalaryHeadId));
            head.Property(h => h.SalaryHeadId).ValueGeneratedNever();
            head.Property(h => h.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        });
        builder.Navigation(rule => rule.SalaryHeads).HasField("salaryHeads").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>dbo.Leave_TypeHistory (insert-only snapshots).</summary>
internal sealed class LeaveTypeHistoryConfiguration : IEntityTypeConfiguration<LeaveTypeHistory>
{
    public void Configure(EntityTypeBuilder<LeaveTypeHistory> builder)
    {
        builder.ToTable("Leave_TypeHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();

        builder.Property(history => history.ChangeType).HasConversion<byte>();
        builder.Property(history => history.Description).HasMaxLength(ValueRules.DescriptionMaxLength).IsRequired();
        builder.Property(history => history.LeaveBaseType).HasConversion<byte>();
        builder.Property(history => history.BalanceUnit).HasConversion<byte>();
        builder.Property(history => history.CycleStartBasis).HasConversion<byte>();
        builder.Property(history => history.CycleLengthMonths).HasConversion<short>();
        builder.Property(history => history.MaxAccumulation).HasPrecision(9, 2);
        builder.Property(history => history.DocumentRequiredAfterDays).HasPrecision(9, 2);
        builder.Property(history => history.DocumentRequiredAfterOccurrences).HasConversion<short?>();
        builder.Property(history => history.DocumentOccurrencePeriodWeeks).HasConversion<short?>();
        builder.Property(history => history.NegativeBalanceLimit).HasPrecision(9, 2);
        builder.Property(history => history.MinEncashment).HasPrecision(9, 2);
        builder.Property(history => history.MaxEncashment).HasPrecision(9, 2);
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

/// <summary>dbo.Leave_TypeRuleHistory (insert-only snapshots; LeaveTypeRuleId deliberately has no FK).</summary>
internal sealed class LeaveTypeRuleHistoryConfiguration : IEntityTypeConfiguration<LeaveTypeRuleHistory>
{
    public void Configure(EntityTypeBuilder<LeaveTypeRuleHistory> builder)
    {
        builder.ToTable("Leave_TypeRuleHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();

        builder.Property(history => history.ChangeType).HasConversion<byte>();
        builder.Property(history => history.DeductionPriority).HasConversion<byte>();
        builder.Property(history => history.Description).HasMaxLength(ValueRules.DescriptionMaxLength).IsRequired();
        builder.Property(history => history.ServiceFrom).HasConversion<short>();
        builder.Property(history => history.ServiceTo).HasConversion<short?>();
        builder.Property(history => history.ServiceUnit).HasConversion<byte>();
        builder.Property(history => history.AccrualInterval).HasConversion<byte>();
        builder.Property(history => history.BalanceUnit).HasConversion<byte>();
        builder.Property(history => history.AccrualAmount).HasPrecision(9, 4);
        builder.Property(history => history.AccrualPerUnitsWorked).HasPrecision(9, 2);
        builder.Property(history => history.MaxAccumulation).HasPrecision(9, 2);
        builder.Property(history => history.MaxCarryForward).HasPrecision(9, 2);
        builder.Property(history => history.CarryForwardExpiryDays).HasConversion<short?>();
        builder.Property(history => history.CarryForwardBalanceThreshold).HasPrecision(9, 2);
        builder.Property(history => history.PaymentType).HasConversion<byte>();
        builder.Property(history => history.SalaryHeadIds).HasMaxLength(1000);
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}
