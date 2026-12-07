using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Domain.Configuration.PublicHolidays;

namespace Platinum.Leave.Infrastructure.Persistence.Configurations;

/// <summary>
/// dbo.Const_Holiday: an existing EMS table, mapped as is (no schema changes). Column types are declared exactly so
/// parameters compare and round-trip without conversion: datetime audit columns (1/300 s precision) and the varchar
/// description. Concurrency is applied explicitly by the repository's conditional UPDATE, not by EF tokens.
/// </summary>
internal sealed class PublicHolidayConfiguration : IEntityTypeConfiguration<PublicHoliday>
{
    public void Configure(EntityTypeBuilder<PublicHoliday> builder)
    {
        builder.ToTable("Const_Holiday", "dbo");
        builder.HasKey(holiday => holiday.Id);
        builder.Property(holiday => holiday.Id).HasColumnName("Holiday_ID").ValueGeneratedOnAdd();

        builder.Ignore(holiday => holiday.YearRange);
        builder.Ignore(holiday => holiday.Month);
        builder.Ignore(holiday => holiday.Day);
        builder.Ignore(holiday => holiday.Version);
        builder.Ignore(holiday => holiday.LastChanged);
        builder.Ignore(holiday => holiday.LastChangedBy);

        builder.Property(holiday => holiday.Description).HasColumnName("HolidayDesc")
            .HasColumnType("varchar(200)").IsUnicode(false).HasMaxLength(200).IsRequired();
        builder.Property(holiday => holiday.HolidayDate).HasColumnType("datetime");
        builder.Property(holiday => holiday.Enabled);
        builder.Property(holiday => holiday.DateCaptured).HasColumnType("datetime");
        builder.Property(holiday => holiday.CapturerId).HasColumnName("CapturerID");
        builder.Property(holiday => holiday.DateModified).HasColumnType("datetime");
        builder.Property(holiday => holiday.ModifierId).HasColumnName("ModifierID");
        builder.Property(holiday => holiday.DayTypeId).HasColumnName("DayTypeID");
        builder.Property(holiday => holiday.TaxYear).HasColumnType("nvarchar(10)").HasMaxLength(10);
        builder.Property(holiday => holiday.CalendarYearFrom).HasColumnType("nvarchar(4)").HasMaxLength(4);
        builder.Property(holiday => holiday.CalendarYearTo).HasColumnType("nvarchar(4)").HasMaxLength(4);
    }
}

/// <summary>dbo.Leave_PublicHolidayHistory (insert-only snapshots, created manually; see docs/public-holidays-notes.md).</summary>
internal sealed class PublicHolidayHistoryConfiguration : IEntityTypeConfiguration<PublicHolidayHistory>
{
    public void Configure(EntityTypeBuilder<PublicHolidayHistory> builder)
    {
        builder.ToTable("Leave_PublicHolidayHistory", "dbo");
        builder.HasKey(history => history.Id);
        builder.Property(history => history.Id).ValueGeneratedOnAdd();

        builder.Ignore(history => history.IsBaseline);
        builder.Ignore(history => history.YearRange);

        builder.HasOne<PublicHoliday>().WithMany().HasForeignKey(history => history.HolidayId).OnDelete(DeleteBehavior.NoAction);

        builder.Property(history => history.ChangeType).HasConversion<byte>();
        builder.Property(history => history.HolidayDesc).HasColumnType("varchar(200)").IsUnicode(false).HasMaxLength(200).IsRequired();
        builder.Property(history => history.HolidayDate).HasColumnType("datetime");
        builder.Property(history => history.DateCaptured).HasColumnType("datetime");
        builder.Property(history => history.CapturerId).HasColumnName("CapturerID");
        builder.Property(history => history.DateModified).HasColumnType("datetime");
        builder.Property(history => history.ModifierId).HasColumnName("ModifierID");
        builder.Property(history => history.DayTypeId).HasColumnName("DayTypeID");
        builder.Property(history => history.TaxYear).HasColumnType("nvarchar(10)").HasMaxLength(10);
        builder.Property(history => history.CalendarYearFrom).HasColumnType("nvarchar(4)").HasMaxLength(4);
        builder.Property(history => history.CalendarYearTo).HasColumnType("nvarchar(4)").HasMaxLength(4);
        builder.Property(history => history.ChangedDate).HasColumnType("datetime2(7)").HasConversion(UtcConverters.Required);
    }
}
