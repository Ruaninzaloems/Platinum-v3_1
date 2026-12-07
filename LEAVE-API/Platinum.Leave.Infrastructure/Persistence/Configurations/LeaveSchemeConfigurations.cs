using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Infrastructure.Persistence.Configurations;

// Map the dbo.Leave_Scheme* tables created manually in EMS (no EF migrations).

/// <summary>dbo.Leave_Scheme. ModifiedDate is the concurrency token and moves on with every scheme or link change.</summary>
internal sealed class LeaveSchemeConfiguration : IEntityTypeConfiguration<LeaveScheme>
{
    public void Configure(EntityTypeBuilder<LeaveScheme> builder)
    {
        builder.ToTable("Leave_Scheme", "dbo");
        builder.HasKey(scheme => scheme.Id);
        builder.Property(scheme => scheme.Id).ValueGeneratedOnAdd();

        builder.Ignore(scheme => scheme.Version);
        builder.Ignore(scheme => scheme.IsOpenEnded);
        builder.Ignore(scheme => scheme.Details);

        builder.Property(scheme => scheme.Description).HasMaxLength(LeaveSchemeDetails.DescriptionMaxLength).IsRequired();
        builder.Property(scheme => scheme.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(scheme => scheme.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional).IsConcurrencyToken();

        // The database FK is NO ACTION; ClientCascade only lets a never-effective link removed from the collection be deleted.
        builder.HasMany(scheme => scheme.Links)
            .WithOne()
            .HasForeignKey(link => link.LeaveSchemeId)
            .OnDelete(DeleteBehavior.ClientCascade);
        builder.Navigation(scheme => scheme.Links).HasField("links").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>dbo.Leave_SchemeLeaveType.</summary>
internal sealed class LeaveSchemeLeaveTypeConfiguration : IEntityTypeConfiguration<LeaveSchemeLeaveType>
{
    public void Configure(EntityTypeBuilder<LeaveSchemeLeaveType> builder)
    {
        builder.ToTable("Leave_SchemeLeaveType", "dbo");
        builder.HasKey(link => link.Id);
        builder.Property(link => link.Id).ValueGeneratedOnAdd();

        builder.Ignore(link => link.IsOpenEnded);

        builder.HasOne<LeaveType>().WithMany().HasForeignKey(link => link.LeaveTypeId).OnDelete(DeleteBehavior.NoAction);

        builder.Property(link => link.CreatedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
        builder.Property(link => link.ModifiedDate).HasPrecision(0).HasConversion(UtcConverters.Optional);
    }
}

/// <summary>dbo.Leave_SchemeHistory (insert-only snapshots).</summary>
internal sealed class LeaveSchemeHistoryConfiguration : IEntityTypeConfiguration<LeaveSchemeHistory>
{
    public void Configure(EntityTypeBuilder<LeaveSchemeHistory> builder)
    {
        builder.ToTable("Leave_SchemeHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();

        builder.Property(history => history.ChangeType).HasConversion<byte>();
        builder.Property(history => history.Description).HasMaxLength(LeaveSchemeDetails.DescriptionMaxLength).IsRequired();
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}

/// <summary>dbo.Leave_SchemeLeaveTypeHistory (insert-only; LeaveSchemeLeaveTypeId deliberately has no FK).</summary>
internal sealed class LeaveSchemeLeaveTypeHistoryConfiguration : IEntityTypeConfiguration<LeaveSchemeLeaveTypeHistory>
{
    public void Configure(EntityTypeBuilder<LeaveSchemeLeaveTypeHistory> builder)
    {
        builder.ToTable("Leave_SchemeLeaveTypeHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();

        builder.Property(history => history.ChangeType).HasConversion<byte>();
        builder.Property(history => history.ChangedDate).HasPrecision(0).HasConversion(UtcConverters.Required);
    }
}
